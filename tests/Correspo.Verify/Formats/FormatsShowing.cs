using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Correspo.Formats;

namespace Correspo.Verify;

/// <summary>The sanitiser, the reader's document and quoted history.</summary>
public sealed class FormatsShowingChecks : IChecks
{
    public string Area => "Formats showing";
    public int Minimum => 87;

    const string Dark = "#1E1E1E", Light = "#F0F0F0";
    static readonly RenderOptions DarkOptions = new() { DarkSurface = true, Background = Dark, Foreground = Light, Link = "#7DB7F0" };

    public Task RunAsync(Suite suite) => Task.Run(() => { Attacks(suite); Kept(suite); Images(suite); Document(suite); Surfaces(suite); Quotes(suite); Letters(suite); });

    /// <summary>Each entry is a different way in. The word "pwn" marks what must never survive.</summary>
    static readonly (string Name, string Html)[] Corpus =
    [
        ("script element", "ok<script>pwn()</script>"),
        ("script split by a comment", "ok<scr<!-- -->ipt>pwn()</script><script/x>pwn()</script>"),
        ("event handler", "ok<img src=cid:a onerror=pwn()><p onclick='pwn()' ONMOUSEOVER=pwn()>x</p>"),
        ("handler after a slash", "ok<img/src=cid:a/onerror=pwn()><svg/onload=pwn()>"),
        ("javascript link", "ok<a href='javascript:pwn()'>x</a>"),
        ("javascript link with entities and control characters", "ok<a href='&#106;ava&#9;scr&#10;ipt&colon;pwn()'>x</a><a href=' \u0001javascript:pwn()'>y</a>"),
        ("vbscript link", "ok<a href='vbscript:pwn()'>x</a><a href='VBScript&colon;pwn()'>y</a>"),
        ("data HTML link", "ok<a href='data:text/html,pwn'>x</a><a href='data:text/html;base64,cHduKCk='>y</a>"),
        ("data SVG image", "ok<img src='data:image/svg+xml;base64,cHdu'><img src=\"data:image/svg+xml,<svg onload=pwn()>\">"),
        ("iframe and srcdoc", "ok<iframe src='https://x.example/pwn' srcdoc='<b>pwn</b>'>pwn</iframe>"),
        ("object, embed and applet", "ok<object data='pwn.swf'><param name=x value=pwn>pwn</object><embed src=pwn><applet code=pwn></applet>"),
        ("form fields", "ok<form action='https://x.example/pwn'><input name=pwn value=pwn><button formaction=pwn>go</button><textarea>pwn</textarea><select><option>pwn</select></form>"),
        ("meta refresh and base", "ok<meta http-equiv=refresh content='0;url=https://x.example/pwn'><base href='https://x.example/pwn/'>"),
        ("external style sheet", "ok<link rel=stylesheet href='https://x.example/pwn.css'><style>@import url(https://x.example/pwn.css);</style>"),
        ("CSS expression and behaviour", "ok<p style='width:expression(pwn());behavior:url(pwn.htc);-moz-binding:url(pwn.xml)'>x</p>"),
        ("CSS escapes", "ok<p style='background:\\75\\72\\6c(javascript:pwn());color:\\65xpression(pwn())'>x</p>"),
        ("CSS comment splitting", "ok<p style='background:ur/**/l(javascript:pwn());width:exp/*x*/ression(pwn())'>x</p>"),
        ("style element escape", "ok<style></style><img src=x onerror=pwn()><style>p{color:red}</style><p>x</p>"),
        ("svg script and link", "ok<svg><script>pwn()</script><a xlink:href='javascript:pwn()'><text>pwn</text></a><image href='https://x.example/pwn'/></svg>"),
        ("svg foreignObject", "ok<svg><foreignObject><img src=x onerror=pwn()></foreignObject></svg>"),
        ("math link", "ok<math><maction actiontype=statusline xlink:href='javascript:pwn()'>pwn</maction></math>"),
        ("namespace confusion", "ok<math><mtext><table><mglyph><style><!--</style><img title='--&gt;&lt;img src=x onerror=pwn()&gt;'></table></mtext></math>"),
        ("noscript confusion", "ok<noscript><p title='</noscript><img src=x onerror=pwn()>'></noscript>"),
        ("template contents", "ok<template><img src=x onerror=pwn()></template>"),
        ("conditional comment", "ok<!--[if gte mso 9]><xml>pwn</xml><img src=x onerror=pwn()><![endif]--><![if pwn]>"),
        ("processing instruction and CDATA", "ok<?xml-stylesheet href='pwn'?><![CDATA[pwn]]>"),
        ("fixed overlay", "ok<div style='position:fixed;top:0;left:0;z-index:9999;animation:pwn 1s'>x</div>"),
        ("image map and ping", "ok<map name=m><area href='javascript:pwn()'></map><a href='https://a.example' ping='https://x.example/pwn' target=pwn>x</a>"),
        ("audio, video and source", "ok<audio src=pwn onloadstart=pwn()></audio><video src=pwn><source src=pwn onerror=pwn()></video>"),
        ("unquoted attribute breakout", "ok<img alt='\"><script>pwn()</script>' src=cid:a><a title=\"'onmouseover=pwn()\" href=https://a.example>x</a>"),
    ];

    /// <summary>What a browser would find after parsing the result again, which is where mutated markup would come alive.</summary>
    static string? Danger(string html)
    {
        var dom = Samples.Dom("<body>" + html + "</body>");
        foreach (var e in dom.Body!.QuerySelectorAll("*"))
        {
            if (e.LocalName is "script" or "style" or "iframe" or "object" or "embed" or "applet" or "form" or "input" or "button" or "textarea" or "select" or "meta" or "base" or "link" or "svg" or "math" or "template" or "video" or "audio" or "noscript") return "<" + e.LocalName + ">";
            foreach (var a in e.Attributes)
            {
                if (a.Name.StartsWith("on") || a.Name is "ping" or "target" or "srcdoc" or "formaction" or "xlink:href") return a.Name;
                if (a.Name is "href" or "src" or "background" && !Regex.IsMatch(a.Value, @"^(https?://|mailto:|cid:|#|data:image/(png|gif|jpeg);base64,)")) return a.Name + "=" + a.Value;
                if (a.Name == "style" && Regex.IsMatch(a.Value, @"expression|javascript|behavior|binding|position|animation|z-index|@import", RegexOptions.IgnoreCase)) return a.Value;
            }
        }
        return null;
    }

    static void Attacks(Suite s)
    {
        foreach (var (name, html) in Corpus)
        {
            string once = Samples.Formats.Sanitise(html), shown = Samples.Formats.Render(Samples.Html(html), new() { AllowRemoteImages = true }).Html;
            var body = shown[(shown.IndexOf("<body>", StringComparison.Ordinal) + 6)..];
            // An inert title may still mention the word, so only live markup counts there.
            var bad = Danger(once) ?? Danger(body) ?? (once != Samples.Formats.Sanitise(once) ? "changes when cleaned again" : null) ?? (once.StartsWith("ok") ? null : "lost the text before it");
            s.Check(bad == null, "blocked: " + name, bad + " in " + once);
        }
        // A click in the reader never leads to a file or another program. What is written or quoted keeps such an address, which was lost until 1.2.
        const string offices = "ok<a href='file://host/pwn'>y</a><a href='ms-word:ofe|u|https://x.example/pwn'>z</a>"; string opened = Samples.Formats.Render(Samples.Html(offices), new()).Html;
        s.Check(Danger(opened[(opened.IndexOf("<body>", StringComparison.Ordinal) + 6)..]) == null && !opened.Contains("pwn") && Samples.Formats.Sanitise(offices).Contains("file://host/pwn"), "blocked in the reader: links to files and programs", opened);
        var tame = Corpus.Where(c => Danger(c.Html) == null).Select(c => c.Name).ToArray();
        // These hide inside comments, attributes or templates until something rewrites them, so they look harmless unprocessed.
        s.Check(tame.Length <= 4, "the detector recognises the attacks before cleaning", string.Join("; ", tame));
        var nested = string.Concat(Enumerable.Repeat("<div><b>", 40_000)) + "deep<script>pwn()</script>";
        s.Check(!Samples.Formats.Sanitise(nested).Contains("pwn"), "eighty thousand nested elements don't exhaust the stack");
        var deep = string.Concat(Enumerable.Repeat("<div>", 380)) + string.Concat(Enumerable.Repeat("<p>x</p>", 3000));
        string[] costly = [string.Concat(Enumerable.Repeat("/**/", 200_000)), string.Concat(Enumerable.Repeat("q * * * * * * * *,", 200)), string.Concat(Enumerable.Repeat("q > * * ~ * + *,", 200)), string.Concat(Enumerable.Repeat("p{color:blue}", 10_000))];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var css in costly) Samples.Formats.Sanitise("<style>" + css + "p{color:red}</style>" + deep);
        s.Check(clock.Elapsed.TotalSeconds < 40, "style sheets built to waste time are cut short", clock.Elapsed.ToString());
        s.Check(Samples.Formats.Sanitise("") == "" && Samples.Formats.PlainText("") == "", "empty input stays empty");
    }

    static void Kept(Suite s)
    {
        var html = Samples.Formats.Sanitise("""
            <html><head><style><!-- p.MsoNormal {margin:0in; color:red; mso-pagination:none} p {color:blue; line-height:115%} #one {color:#008000} p.late {font-weight:bold !important} a:hover {color:lime} @media print {p {display:none}} --></style></head>
            <body dir="RTL" bgcolor="FFFFEE" style="font-family:Dubai"><p class="MsoNormal">a</p><p class=MsoNormal id=one>b</p><p class=late style="font-weight:normal;color:#123456">c</p><o:p>&nbsp;</o:p></body></html>
            """);
        var dom = Samples.Dom(html);
        string Style(string text) => dom.QuerySelectorAll("p").Single(p => p.TextContent == text).GetAttribute("style")!;
        s.Check(Style("a").Contains("color: #FF0000") && Style("a").Contains("margin: 0") && Style("a").Contains("line-height: 115%"), "class rule beats element rule and both apply", html);
        s.Check(Style("b").Contains("color: #008000"), "id rule beats class rule", html);
        s.Check(Style("c").Contains("color: #123456") && Style("c").Contains("font-weight: bold"), "inline style wins except over important rules", html);
        s.Check(!html.Contains("mso-") && !html.Contains("lime") && !html.Contains("display") && !html.Contains("class="), "hover, print and Office-only rules are left out", html);
        s.Check(dom.QuerySelector("body > div[dir=rtl]")?.GetAttribute("style") is { } wrapper && wrapper.Contains("#FFFFEE") && wrapper.Contains("Dubai"), "body direction, background and font move to a wrapper", html);

        const string signature = """
            <table cellpadding="0" cellspacing="0" border="0" style="border-collapse:collapse"><tr><td valign="top" style="padding-right:12pt"><img src="cid:mark" width="96" height="40" alt="Cove"></td>
            <td width="3" style="width:3px;background:linear-gradient(180deg,#0B5394 0%,#7DB7F0 100%)">&nbsp;</td>
            <td style="padding-left:12pt"><b style="color:#0B5394">Lina Haddad</b><br><table><tr><td width="60">Mobile</td><td><a href="tel:+000">+000</a></td></tr><tr><td>Email</td><td><a href="mailto:lina@studio.example">lina@studio.example</a></td></tr></table><i>Made with care</i></td></tr></table>
            """;
        var clean = Samples.Dom(Samples.Formats.Sanitise(signature));
        var cells = clean.QuerySelectorAll("body > table > tbody > tr > td");
        s.Check(cells.Length == 3 && cells[0].QuerySelector("img[src='cid:mark'][width='96'][height='40']") != null, "signature keeps its logo on the left at its size", clean.Body!.InnerHtml);
        s.Check(cells[1].GetAttribute("style") is { } divider && divider.Contains("linear-gradient(") && divider.Contains("#0B5394") && divider.Contains("#7DB7F0") && divider.Contains("width: 3px"), "signature keeps its gradient divider", cells[1].OuterHtml);
        s.Check(cells[2].QuerySelectorAll("table tr").Select(r => string.Join("=", r.Children.Select(c => c.TextContent))).SequenceEqual(["Mobile=+000", "Email=lina@studio.example"]) && cells[2].QuerySelector("i")?.TextContent == "Made with care", "signature keeps its aligned fields and tagline", cells[2].OuterHtml);
        s.Equal("<div class=\"correspo-signature\" data-signature=\"7\">x</div>", Samples.Formats.Sanitise("<div class=\"correspo-signature other\" data-signature=\"7\" data-track=\"1\">x</div>"), "Correspo's own markers survive and foreign ones don't");
    }

    static void Images(Suite s)
    {
        const string html = """
            <body background="https://body.example/a.png"><img src="https://one.example/1.gif" width="1" height="1"><img srcset="//two.example/s.png 2x, //two.example/l.png 3x">
            <p style="background:#fff url('http://three.example/b.png')">text</p><table background="https://four.example/t.png"><tr><td style="background-image:image-set('https://five.example/i.png' 1x)">x</td></tr></table>
            <video poster="https://six.example/p.jpg"></video><img src="cid:logo"><p style="list-style-image:url(https://seven.example/l.png)">y</p><img src="cid:gone" alt="Missing"></body>
            """;
        var c = Samples.Html(html, new AttachmentInfo("1-2/x", "logo.png", "image/png", 3, true, "LOGO"));
        var shown = Samples.Formats.Render(c, new());
        s.Equal(8, shown.BlockedImages, "every remote picture is counted");
        s.Equal("body.example,five.example,four.example,one.example,seven.example,six.example,three.example,two.example", string.Join(",", shown.RemoteHosts), "every remote host is listed once");
        s.Check(!shown.Html.Contains(".example"), "no remote address is left in the document", shown.Html);
        s.Check(shown.Html.Contains($"src=\"{RenderedMessage.PartPrefix}1-2%2Fx\""), "inline picture is addressed by its escaped attachment id", shown.Html);
        var policy = Policy(shown.Html);
        s.Check(policy.Contains($"img-src {RenderedMessage.Origin} data:;") && policy.StartsWith("default-src 'none'"), "content policy allows only the message's own pictures", policy);

        var allowed = Samples.Formats.Render(c, new() { AllowRemoteImages = true });
        s.Check(allowed.BlockedImages == 0 && allowed.RemoteHosts.Count == 0 && allowed.RemoteImages.Values.Contains("https://one.example/1.gif") && allowed.RemoteImages.Values.Contains("https://two.example/s.png"), "allowed pictures are listed with their web addresses", string.Join(" ", allowed.RemoteImages.Values));
        s.Check(!allowed.Html.Contains(".example") && allowed.RemoteImages.Keys.Count(id => allowed.Html.Contains(RenderedMessage.PartPrefix + id)) >= 5, "but the document asks only for parts of its own message", allowed.Html);
        s.Equal(policy, Policy(allowed.Html), "and its policy stays as closed as before");
        var twice = Samples.Formats.Render(Samples.Html("<img src=\"https://one.example/a.png\"><img src=\"HTTPS://one.example/a.png\"><img src=\"https://message.correspo.invalid/part/1\">"), new() { AllowRemoteImages = true });
        s.Check(twice.RemoteImages.Count == 2 && twice.Html.Contains("/part/remote-2\"") && !twice.Html.Contains("/part/1\""), "a picture used twice is one address, and a message can't name another part as its own", twice.Html);

        var lines = Correspo.Formats.Heading.Read("Received: x\r\nSubject: =?utf-8?B?2YXYsdin2KzYudip?= of the\r\n From: Director <director@company.example>\r\nFROM: =?utf-8?B?2YTZitmG?= <leen@north.example>\r\nTo: a@north.example,\r\n\tb@north.example,\r\n c@north.example\r\nFrom: Second <second@company.example>\r\nDate: Mon, 1 Jun 2026 08:00:00 +0000");
        s.Equal("From=\u0644\u064A\u0646 <leen@north.example>|To=a@north.example, b@north.example, c@north.example", string.Join("|", lines.Where(l => l.Name is "From" or "To").Select(l => l.Name + "=" + System.Text.RegularExpressions.Regex.Replace(l.Value, @"\s+", " "))), "the heading of an attached message has one readable sender and every recipient");
        s.Equal("\u0645\u0631\u0627\u062C\u0639\u0629 of the From: Director <director@company.example>", lines.Single(l => l.Name == "Subject").Value, "a folded subject is shown whole and can't pass for a sender");
        s.Check(Samples.Formats.EditableHtml(c).Contains("src=\"cid:logo\""), "editable markup keeps cid references");
    }

    static string Policy(string html) => Samples.Dom(html).QuerySelector("meta[http-equiv='Content-Security-Policy']")?.GetAttribute("content") ?? "";

    static void Document(Suite s)
    {
        var c = Samples.Html("<p>Hello <b>there</b></p>") with { Text = "Hello there\n\nمرحبا <b>\n  two  spaces" };
        var shown = Samples.Formats.Render(c, new());
        s.Equal(Samples.Key, shown.Key, "document carries the message key");
        s.Check(shown.Html.StartsWith("<!DOCTYPE html") && Regex.IsMatch(Policy(shown.Html), "script-src 'none'.*form-action 'none'; base-uri 'none'$"), "document is complete and forbids scripts and forms", Policy(shown.Html));
        var plain = Samples.Formats.Render(c, new() { PlainText = true });
        s.Check(plain.Html.EndsWith("<body><div>Hello there</div><div><br></div><div dir=\"rtl\">مرحبا &lt;b&gt;</div><div>&nbsp;&nbsp;two &nbsp;spaces</div></body></html>") && plain.BlockedImages == 0, "plain text view shows the text and nothing else", plain.Html);
        var odd = Samples.Formats.Render(c, new() { Background = "red;}</style><script>", Foreground = "url(x)", Link = "" });
        s.Check(!odd.Html.Contains("<script") && odd.Html.Contains("background:#FFFFFF"), "invalid colours in the options are ignored", odd.Html);
    }

    static (Colour Paper, Colour Ink) Page(string html)
    {
        var css = Regex.Match(html, @"html,body\{background:(#\w+)\}body\{margin:[^;]+;color:(#\w+)");
        return (Colour.Parse(css.Groups[1].Value)!.Value, Colour.Parse(css.Groups[2].Value)!.Value);
    }

    /// <summary>The worst contrast between any text and what is painted behind it.</summary>
    static double Worst(string html)
    {
        var (paper, ink) = Page(html);
        double worst = 21;
        void Walk(IElement e, Colour back, Colour text)
        {
            foreach (var d in Css.Declarations(e.GetAttribute("style") ?? "").Prepend(new("background-color", e.GetAttribute("bgcolor") ?? "")).Prepend(new("color", e.GetAttribute("color") ?? "")))
                if (d.Name == "color") text = Colour.Parse(d.Value) ?? text;
                else if (d.Name is "background" or "background-color") back = Colour.Parse(d.Value.Split(' ')[^1]) ?? back;
            if (e.ChildNodes.OfType<IText>().Any(t => !string.IsNullOrWhiteSpace(t.Data))) worst = Math.Min(worst, text.Contrast(back));
            foreach (var child in e.Children) Walk(child, back, text);
        }
        foreach (var child in Samples.Dom(html).Body!.Children) Walk(child, paper, ink);
        return worst;
    }

    static void Surfaces(Suite s)
    {
        var bare = Samples.Html("<p>No colours</p>");
        var darkBare = Samples.Formats.Render(bare, DarkOptions);
        s.Check(Worst(Samples.Formats.Render(bare, new()).Html) > 10 && Worst(darkBare.Html) > 10 && Page(darkBare.Html).Paper == Colour.Parse(Dark), "a message without colours is readable on both surfaces");
        const string coloured = "<div style='color:#1F497D'><p>a</p><p style='color:black'>b</p><table><tr><td bgcolor=#FFFFFF>c</td><td style='background:#FFF2CC;color:#7F6000'>d</td><td style='background:#0B5394'>e</td></tr></table><font color=navy>f</font></div>";
        var dark = Samples.Formats.Render(Samples.Html(coloured), DarkOptions);
        s.Check(Worst(dark.Html) >= 4.4 && dark.Notice == null, "coloured text stays readable on a dark surface", $"{Worst(dark.Html):N2} {dark.Html}");
        s.Check(Samples.Formats.Render(Samples.Html(coloured), new()).Html.Contains("#1F497D"), "original colours are the default");
        var designed = Samples.Formats.Render(Samples.Html("<div style='background:linear-gradient(#ffffff,#eeeeee)'><p style='color:#333333'>Poster</p></div>"), DarkOptions);
        // Until 0.2 such a message kept white paper and said so. Now a dark theme shows every message dark, as Outlook does.
        var poster = Samples.Dom(designed.Html).QuerySelector("div")!; var stops = Regex.Matches(poster.GetAttribute("style")!, "#[0-9A-Fa-f]{6}").Select(m => Colour.Parse(m.Value)!.Value).ToList();
        var posterText = Colour.Parse(Css.Declarations(poster.QuerySelector("p")!.GetAttribute("style")!).Last(d => d.Name == "color").Value)!.Value;
        s.Check(designed.Notice == null && Page(designed.Html).Paper == Colour.Parse(Dark) && stops.Count == 2 && stops.All(c => c.Luminance < .12 && posterText.Contrast(c) >= 4.5), "a message with a gradient turns dark stop by stop and its text stays readable", designed.Html);

        // ---- Dark, the way Outlook does it ----
        var paper = Colour.Parse(Dark)!.Value; var ink = Colour.Parse(Light)!.Value;
        IElement Shown(string html, bool remote = false) => Samples.Dom(Samples.Formats.Render(Samples.Html(html), DarkOptions with { AllowRemoteImages = remote }).Html).Body!;
        Colour Of(IElement e, string name) => Colour.Parse(Regex.Match(Css.Declarations(e.GetAttribute("style") ?? "").Last(d => d.Name == name).Value, @"#[0-9A-Fa-f]{6}").Value)!.Value;
        // The angle between two hues, whatever their lightness.
        static double Turn(Colour a, Colour b) { double d = Math.Abs(a.Lch.H - b.Lch.H) % (2 * Math.PI); return Math.Min(d, 2 * Math.PI - d); }
        var sheet = Shown("<div style='background:#ffffff;color:#000000'>x</div>").QuerySelector("div")!;
        s.Check(Of(sheet, "background") == paper && Of(sheet, "color") == ink, "white paper becomes the page itself and black text its ink", sheet.OuterHtml);
        var tint = Shown("<div style='background-color:#FFF2CC'>note</div><div style='background-color:#DDEBF7'>note</div>");
        var (yellow, blue) = (Of(tint.QuerySelectorAll("div")[0], "background-color"), Of(tint.QuerySelectorAll("div")[1], "background-color"));
        s.Check(yellow != paper && yellow.Luminance < .12 && Turn(yellow, Colour.Parse("#FFF2CC")!.Value) < .4 && Turn(blue, Colour.Parse("#DDEBF7")!.Value) < .4 && Turn(yellow, blue) > 1, "a pale panel turns dark and can still be told by its colour", tint.InnerHtml);
        var button = Shown("<a href='https://northline.example/' style='background-color:#0B5394;color:#ffffff'>Open</a>").QuerySelector("a")!;
        s.Check(Of(button, "background-color") == Colour.Parse("#0B5394") && Of(button, "color") == Colour.White, "a strongly coloured button stays exactly as it was sent", button.OuterHtml);
        var words = Shown("<p style='color:#C00000'>red</p><p style='color:#1F497D'>blue</p><p style='color:#00B050'>green</p>");
        s.Check(new[] { (0, "#C00000"), (1, "#1F497D"), (2, "#00B050") }.All(p => Of(words.QuerySelectorAll("p")[p.Item1], "color") is var c && c.Contrast(paper) >= 4.5 && Turn(c, Colour.Parse(p.Item2)!.Value) < .35), "red, blue and green text stay red, blue and green at 4.5 to 1 or better", words.InnerHtml);
        var quoted = Shown("<blockquote style='border-left:3px solid #4472C4;border-top:1px solid #E1E1E1'>earlier</blockquote>").QuerySelector("blockquote")!;
        var (rule, hair) = (Of(quoted, "border-left"), Of(quoted, "border-top"));
        s.Check(Turn(rule, Colour.Parse("#4472C4")!.Value) < .35 && rule.Lch.C > .08 && rule.Contrast(paper) >= 2 && hair.Contrast(paper) is > 1.08 and < 2.2, "the rule beside a quote keeps its colour and a hairline stays faint", quoted.OuterHtml);
        var over = Shown("<table background='https://pictures.example/sky.png'><tr><td style='color:#333333'>Poster <a href='https://northline.example/'>more</a><img src='https://pictures.example/logo.png'></td></tr></table><p style='color:#333333'>after</p>", remote: true);
        s.Check(Of(over.QuerySelector("table")!, "background-color") == Colour.White && Of(over.QuerySelector("td")!, "color") == Colour.Parse("#333333") && Of(over.QuerySelector("a")!, "color") == DarkSurface.Link && Of(over.QuerySelector("body > p")!, "color").Contrast(paper) >= 4.5,
            "text over a picture keeps the sender's colours on the sender's paper, and the text after it is light again", over.InnerHtml);
        var hidden = Shown("<span style='color:#ffffff'>preview line</span><div style='background:#0B5394'><span style='color:#0B5394'>x</span></div>");
        s.Check(Of(hidden.QuerySelectorAll("span")[0], "color").Contrast(paper) < 1.35 && Of(hidden.QuerySelectorAll("span")[1], "color") == Colour.Parse("#0B5394"), "text that was hidden in the message is not brought to light", hidden.InnerHtml);
        var marks = Shown("<img src='https://pictures.example/a.png'><table><tr><td bgcolor='#FFD966'><img src='https://pictures.example/b.png'></td><td bgcolor='#ffffff'><img src='https://pictures.example/c.png'></td></tr></table>", remote: true);
        s.Check(marks.QuerySelectorAll("img")[0].HasAttribute("data-on-dark") && marks.QuerySelectorAll("img")[2].HasAttribute("data-on-dark") && !marks.QuerySelectorAll("img")[1].HasAttribute("data-on-dark") && !over.QuerySelector("img")!.HasAttribute("data-on-dark") && marks.QuerySelectorAll("img").All(i => i.GetAttribute("src")!.Contains("remote-")),
            "pictures are left alone and only marked where the page behind them turned dark", marks.InnerHtml);
        var veil = Samples.Formats.Render(Samples.Html("<div style='background-color:rgba(0,0,0,0.05)'><p>shaded</p></div><div style='background-color:rgba(255,255,255,0)'><p>clear</p></div>"), DarkOptions);
        s.Check(Worst(veil.Html) >= 4.5 && Samples.Dom(veil.Html).QuerySelectorAll("div").Select(d => Colour.Parse(Css.Declarations(d.GetAttribute("style")!)[0].Value)).ToList() is [{ } shade, _] && shade != paper && shade.Luminance < .12, "a faint veil of black is a light grey panel, and a clear one is no panel at all", veil.Html);
        var letter = "<div style='background:#f4f4f4'><table width=600 bgcolor='#ffffff'><tr><td style='background:#0B5394;color:#ffffff'>Northline</td></tr><tr><td style='color:#444444'>Hello <a href='https://northline.example/'>read on</a><p style='background:#FFF2CC;color:#7F6000'>Offer</p></td></tr><tr><td bgcolor='#eeeeee'><font color='#888888'>You get this because you asked.</font></td></tr></table></div>";
        var news = Samples.Formats.Render(Samples.Html(letter), DarkOptions);
        s.Check(Worst(news.Html) >= 4.5 && news.Html.Contains("#0B5394") && !Regex.IsMatch(news.Html, "(?i)#f4f4f4|#eeeeee|bgcolor=\"#ffffff\""), "a newsletter built of tables is dark throughout and every text in it has 4.5 to 1 or better", $"{Worst(news.Html):N2} {news.Html}");
        s.Equal(Samples.Formats.Render(Samples.Html(letter), new()).Html, Samples.Formats.Render(Samples.Html(letter), new() { Background = "#FFFFFF", Foreground = "#1B1B1B", Link = "#0B63B6" }).Html, "without the dark page not one colour of the message changes");
        s.Check(Regex.Matches(Samples.Formats.Render(Samples.Html(letter), new()).Html, "(?i)#f4f4f4|#0B5394|#444444|#FFF2CC|#7F6000|#eeeeee|#888888").Select(m => m.Value.ToUpperInvariant()).Distinct().Count() == 7 && !Samples.Formats.Render(Samples.Html(letter), new()).Html.Contains("data-on-dark"), "and all seven of them are still there, with no mark of the dark page");
        var original = Samples.Formats.Render(Samples.Html("<p style='color:#000080'>x</p>"), new() { Background = Dark, Foreground = Light });
        s.Check(Page(original.Html).Paper == Colour.White && original.Html.Contains("#000080"), "original colours meant for white paper get white paper");
    }

    /// <summary>A browser falls back to Times New Roman. Nothing a sender leaves out may lead there.</summary>
    static void Letters(Suite s)
    {
        string Shown(string html) => Samples.Formats.Render(Samples.Html(html), new RenderOptions()).Html; const string Ours = "Aptos,Calibri,'Segoe UI',sans-serif";
        s.Check(Shown("<p style='font-family:Aptos'>x</p>").Contains("font-family:Aptos," + Ours), "a font this PC may not have ends with the reader's own", Shown("<p style='font-family:Aptos'>x</p>"));
        s.Check(Shown("<p style='font:12.0pt \"Aptos Display\"'>x</p>").Contains(Ours.Split(',')[1]) && Shown("<font face='Helvetica Neue'>x</font>").Contains("Helvetica Neue,Aptos,Calibri,Segoe UI,sans-serif"), "also in the short form and in an old font element", Shown("<font face='Helvetica Neue'>x</font>"));
        s.Check(!Shown("<div style='font-family:-webkit-standard'>x</div>").Contains("webkit") && !Shown("<div style='font-family:-webkit-standard,serif'>x</div>").Contains("webkit"), "Apple Mail's word for the reader's font means ours");
        s.Check(Shown("<p style='font-family:Garamond'>x</p>").Contains("Garamond,Georgia,serif") && Shown("<p style='font-family:Menlo'>x</p>").Contains("Menlo,Consolas,monospace") && Shown("<p style='font-family:Arial,sans-serif'>x</p>").Replace(", ", ",").Replace(": ", ":").Contains("font-family:Arial,sans-serif"), "a font with serifs stays one, so does an even one, and a complete list isn't touched", Shown("<p style='font-family:Garamond'>x</p><p style='font-family:Menlo'>x</p><p style='font-family:Arial,sans-serif'>x</p>"));
        string head = "<div style='font-family:\"Times New Roman\",serif'><p><b>From: </b>Dana<br><b>Date: </b>Monday, 7 December 2026 at 10:00<br><b>To: </b>Sam<br><b>Subject: </b>Proof</p><p>Body</p></div>", shown = Shown(head);
        var dom = Samples.Dom(shown); string Family(string word) { for (var e = dom.Body!.Descendants<AngleSharp.Dom.IText>().First(t => t.Data.Contains(word)).ParentElement; e != null; e = e.ParentElement) if (e.GetAttribute("style") is { } style && style.Contains("font-family")) return style; return ""; }
        s.Check(Family("From").Contains("Calibri") && Family("Monday").Contains("Calibri") && Family("Proof").Contains("Calibri") && Family("Body").Contains("Times"), "the head a mail program wrote over a quoted email gets the reader's font, and the text a person wrote keeps theirs", shown);
    }

    static void Quotes(Suite s)
    {
        var header = new MessageHeader
        {
            Key = Samples.Key, FolderId = "inbox", InternetMessageId = "<a.1@studio.example>", Subject = "Proof <v3> | مراجعة", From = new("Lina Haddad", "lina@studio.example"),
            To = [new("Omar", "omar@studio.example"), new("", "desk@studio.example")], Cc = [new("سارة", "sara@studio.example")], Bcc = [new("Hidden Person", "hidden@studio.example")],
            Sent = new(2026, 3, 4, 9, 5, 0, TimeSpan.Zero), Received = new(2026, 3, 4, 9, 6, 0, TimeSpan.Zero)
        };
        var content = Samples.Html("<html dir=rtl><head><style>p{color:#C00000}</style></head><body><p>النص الكامل</p><table><tr><td>1</td></tr></table><img src='cid:logo'><script>pwn()</script></body></html>") with { Text = "a simplified preview" };
        var quote = Samples.Formats.Quote(header, content);
        var dom = Samples.Dom(quote);
        var block = dom.QuerySelector("div.correspo-quote");
        s.Check(block?.GetAttribute("data-source") == "a.1@studio.example" && dom.Body!.ChildElementCount == 1, "history sits in one marked block", quote);
        s.Check(dom.QuerySelector("div.correspo-quote > div")!.GetAttribute("style")!.Contains("border-top:solid #E1E1E1 1.0pt"), "separator has Outlook's top border");
        s.Equal("From:|Sent:|To:|Cc:|Subject:", string.Join("|", dom.QuerySelectorAll("div.correspo-quote > div:first-child b").Select(b => b.TextContent)), "labels are in Outlook's order");
        s.Check(dom.Body!.TextContent.Contains("From: Lina Haddad <lina@studio.example>") && dom.Body.TextContent.Contains("To: Omar <omar@studio.example>; desk@studio.example") && dom.Body.TextContent.Contains("Subject: Proof <v3> | مراجعة"), "people and subject are written in full and escaped", dom.Body.TextContent);
        s.Check(quote.Contains(Quotation.When(header.Sent)) && Quotation.When(header.Sent).Contains(header.Sent.ToLocalTime().Minute.ToString("00")) && Quotation.When(header.Sent).Contains("2026"), "sent time is shown in local time", Quotation.When(header.Sent));
        s.Check(!quote.Contains("idden", StringComparison.OrdinalIgnoreCase) && !quote.Contains("Bcc"), "blind copies never reach a quote");
        s.Check(dom.QuerySelector("div.correspo-quote > div[dir=rtl] > p")?.GetAttribute("style")?.Contains("#C00000") == true && quote.Contains("<td>1</td>") && quote.Contains("cid:logo") && !quote.Contains("simplified") && !quote.Contains("pwn"), "the complete original body is quoted with its direction", quote);
        var again = Samples.Dom(Samples.Formats.Sanitise(quote)).QuerySelector("div.correspo-quote[data-source='a.1@studio.example'] > div");
        s.Check(again?.GetAttribute("style")?.Contains("#E1E1E1") == true && again.QuerySelectorAll("b").Length == 5, "marker, border and labels survive sanitising", again?.OuterHtml);
        s.Check(Samples.Formats.PlainText(quote).StartsWith("From: Lina Haddad <lina@studio.example>\nSent: "), "quote reads properly as text", Samples.Formats.PlainText(quote));
        var second = Samples.Formats.Quote(header, Samples.Html("<p>Reply</p>" + quote));
        // The mark on the earlier one came from somebody else's email, so it means nothing here. Its line and its header stay, and by those it is known.
        s.Check(Samples.Dom(second).QuerySelectorAll("div.correspo-quote").Length == 1 && Regex.Count(Samples.Dom(second).Body!.TextContent, "From: Lina Haddad") == 2 && Regex.Count(second, "border-top:\\s*(?:solid #E1E1E1 1.0pt|1pt solid #E1E1E1)") == 2, "earlier history stays inside newer history", second);
        var delegated = Samples.Formats.Quote(header with { Sender = new("Desk", "desk@studio.example"), Sent = default, Received = default }, content);
        s.Check(delegated.Contains("Desk &lt;desk@studio.example&gt; on behalf of Lina Haddad") && !delegated.Contains("Sent:"), "a delegate is named and a missing date is left out", delegated);
    }
}
