using System.Diagnostics;
using System.Text;
using AngleSharp.Dom;
using Correspo.Formats;

namespace Correspo.Verify;

public sealed class FormatsRtfChecks : IChecks
{
    public string Area => "Formats rich text";
    public int Minimum => 34;

    internal const string Encapsulated = """
        {\rtf1\ansi\ansicpg1252\fromhtml1 \deff0{\fonttbl{\f0\fswiss Arial;}{\f1\fswiss\fcharset178 Arial;}}
        {\*\htmltag19 <html>}{\*\htmltag34 <head>}{\*\htmltag241 <style>p.x\{margin:0\}</style>}{\*\htmltag41 </head>}{\*\htmltag50 <body dir="rtl">}{\*\htmltag64 <p class="x">}\htmlrtf {\htmlrtf0 \htmlrtf\f1\htmlrtf0 \'e3\'d1\'cd\'c8\'c7{\*\htmltag84 &nbsp;}\htmlrtf \'a0\htmlrtf0 \htmlrtf\f0\htmlrtf0 caf\'e9\htmlrtf\par}\htmlrtf0
        {\*\htmltag72 </p>}{\*\htmltag84 <img src="cid:logo@x">}{\*\htmltag58 </body>}{\*\htmltag27 </html>}}
        """;
    const string Head = @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fswiss\fcharset0 Calibri;}{\f1\fswiss\fcharset178 Arial;}{\f2\froman\fcharset2 Symbol;}}{\colortbl;\red31\green73\blue125;\red192\green0\blue0;\red255\green255\blue0;}";
    const string ListTable = """
        {\*\listtable{\list\listtemplateid1{\listlevel\levelnfc0\levelnfcn0\leveljc0\levelstartat3\levelfollow0{\leveltext\'02\'00.;}{\levelnumbers\'01;}\fi-360\li720}{\listlevel\levelnfc4\levelnfcn4\leveljc0\levelstartat1\levelfollow0{\leveltext\'02\'01.;}{\levelnumbers\'01;}\fi-360\li1440}{\listlevel\levelnfc23\levelnfcn23\leveljc0\levelstartat1\levelfollow0{\leveltext\'01\u-3913 ?;}{\levelnumbers;}\f2\fi-360\li2160}\listid11}}{\*\listoverridetable{\listoverride\listid11\listoverridecount0\ls1}}
        """;

    static MessageContent Read(string rtf) => Samples.Formats.Read(Samples.Key, new RawMessage { Native = BodyFormat.RichText, Rtf = Encoding.Latin1.GetBytes(rtf) });
    static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    public Task RunAsync(Suite suite) => Task.Run(() => { Kinds(suite); Text(suite); Lists(suite); Tables(suite); Pictures(suite); Hostile(suite); });

    static void Kinds(Suite s)
    {
        s.Equal(RtfKind.Html, Rtf.Classify(Encapsulated), "wrapped HTML is recognised from its first tokens");
        s.Equal(RtfKind.Native, Rtf.Classify(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Arial;}} The word \\fromhtml1 in the text\par}"), "fromhtml later in the document doesn't count");
        var c = Read(Encapsulated);
        s.Check(c.Native == BodyFormat.Html && c.Html.Contains("مرحبا&nbsp;café"), "wrapped HTML decodes each font with its own code page", c.Html);
        s.Check(c.Html.Contains("p.x{margin:0}") && c.Html.Contains("dir=\"rtl\"") && c.Html.Contains("cid:logo@x"), "wrapped HTML keeps its style block, direction and pictures", c.Html);
        var text = Read("{\\rtf1\\ansi\\ansicpg1252\\fromtext \\deff0{\\fonttbl{\\f0\\fswiss Arial;}{\\f1\\fswiss\\fcharset178 Arial;}}\\f0 Hello\\par\n\\f1\\'e3\\'d1\\'cd\\'c8\\'c7\\par\n\\par\\f0\\tab x}");
        s.Check(text.Native == BodyFormat.PlainText && text.Text == "Hello\nمرحبا\n\n\tx", "wrapped plain text is reported as plain text", text.Text);
    }

    static void Text(Suite s)
    {
        var c = Read(Head + @"\pard\plain\f0\fs22\cf1 Hello {\b bold} {\i slanted} {\ul under} {\strike struck} {\highlight3 marked} x{\super 2}\par\pard\plain\f0\fs32\qc\sb120\sa240 centred\line second\tab tab\par\pard\plain\f0\fs22\fi720\li360 indented\par"
            + @"\pard\plain\rtlpar\qr\f1\fs24 \'e3\'d1\'cd\'c8\'c7 {\f0 Cove AR26} \'c7\'e1\'c2\'e4\par\pard\plain\f0\fs22 See {\field{\*\fldinst HYPERLINK ""https://site.example/a?b=1&c=2""}{\fldrslt the page}}\par}");
        var dom = Samples.Dom(c.Html);
        var p = dom.QuerySelectorAll("p");
        string Style(IElement e) => e.GetAttribute("style") ?? "";
        s.Equal(BodyFormat.RichText, c.Native, "native RTF is reported as rich text");
        s.Equal("bold|slanted|under|struck|2", string.Join("|", new[] { "b", "i", "u", "s", "sup" }.Select(t => p[0].QuerySelector(t)?.TextContent)), "emphasis is kept");
        s.Check(Style(p[0]).Contains("font-family:'Calibri';font-size:11pt") && c.Html.Contains("color:#1F497D") && c.Html.Contains("background-color:#FFFF00\">marked"), "font, size, colour and highlight are kept", c.Html);
        s.Check(Style(p[1]).Contains("margin:6pt 0pt 12pt 0pt;text-align:center") && Style(p[1]).Contains("font-size:16pt") && p[1].QuerySelector("br") != null, "alignment, spacing and line breaks are kept", p[1].OuterHtml);
        s.Check(Style(p[2]).Contains("margin:0pt 0pt 0pt 18pt") && Style(p[2]).Contains("text-indent:36pt"), "indents are kept", p[2].OuterHtml);
        s.Check(p[3].GetAttribute("dir") == "rtl" && Style(p[3]).Contains("text-align:right") && p[3].TextContent == "مرحبا Cove AR26 الآن", "bilingual paragraph runs right to left in logical order", p[3].OuterHtml);
        s.Check(p[0].GetAttribute("dir") == null && !Style(p[0]).Contains("text-align"), "English paragraph gets no direction or alignment of its own", p[0].OuterHtml);
        s.Check(p[4].QuerySelector("a")?.GetAttribute("href") == "https://site.example/a?b=1&c=2" && !p[4].OuterHtml.Contains("color:"), "hyperlink is kept and gains no invented colour", p[4].OuterHtml);
        s.Equal("Hello bold slanted under struck marked x2", c.Text.Split('\n')[0], "text version is readable");
        s.Check(Samples.Formats.Render(c, new()).Html.Contains("dir=\"rtl\""), "direction survives rendering");
    }

    static void Lists(Suite s)
    {
        var c = Read(Head + ListTable + """
            \pard\plain\ls1\ilvl0\fi-360\li720{\listtext\f0 3.\tab}\f0\fs22 third\par
            {\listtext\f0 4.\tab}fourth\par
            \pard\ls1\ilvl1\fi-360\li1440{\listtext\f0 a.\tab}nested a\par
            {\listtext\f0 b.\tab}nested b\par
            \pard\ls1\ilvl2\fi-360\li2160{\listtext\f2 \'b7\tab}deep\par
            \pard\ls1\ilvl0\fi-360\li720{\listtext\f0 5.\tab}fifth\par
            \pard\plain\f0 after\par}
            """);
        var dom = Samples.Dom(c.Html);
        var outer = dom.QuerySelector("ol")!;
        s.Check(outer.GetAttribute("start") == "3" && outer.Children.Count(e => e.LocalName == "li") == 3, "numbered list keeps its start and items", c.Html);
        s.Check(dom.QuerySelector("body > ol > li:nth-child(2) > ol > li:nth-child(2) > ul > li")?.TextContent == "deep", "three list levels are truly nested", c.Html);
        s.Check(outer.QuerySelector("ol")!.GetAttribute("style")!.Contains("lower-alpha") && !c.Html.Contains("a.<"), "second level uses letters and no typed marker is left over", c.Html);
        s.Equal("3. third\n4. fourth\n   a. nested a\n   b. nested b\n      • deep\n5. fifth\nafter", c.Text, "list text shows the real numbers");
        var arabic = Read(Head + ListTable + @"\pard\plain\rtlpar\qr\ls1\ilvl0\fi-360\li720{\listtext\f0 3.\tab}\f1\fs22 \'e3\'d1\'cd\'c8\'c7\par}");
        s.Check(Samples.Dom(arabic.Html).QuerySelector("ol")!.GetAttribute("dir") == "rtl" && arabic.Html.Contains("padding-right:"), "Arabic list puts its numbers on the right", arabic.Html);
    }

    static void Tables(Suite s)
    {
        var c = Read(Head + """
            \trowd\trgaph108\trleft0\clvmgf\clbrdrt\brdrs\brdrw10\clbrdrl\brdrs\brdrw10\clbrdrb\brdrs\brdrw10\clbrdrr\brdrs\brdrw10\clcbpat3\cellx2000\clmgf\clbrdrt\brdrs\brdrw10\cellx4000\clmrg\cellx6000
            \pard\plain\f0\intbl A\cell B\cell\cell\row
            \trowd\trgaph108\trleft0\clvmrg\cellx2000\cellx4000\cellx6000
            \pard\intbl\cell C\cell D\cell\row
            \pard after\par
            \trowd\rtlrow\cellx3000\cellx6000\pard\plain\intbl\rtlpar\qr\f1 \'c7\cell\'c8\cell\row\pard\plain end\par}
            """);
        var dom = Samples.Dom(c.Html);
        var cells = dom.QuerySelector("table")!.QuerySelectorAll("td");
        s.Equal("A:1x2|B:2x1|C:1x1|D:1x1", string.Join("|", cells.Select(t => $"{t.TextContent}:{t.GetAttribute("colspan") ?? "1"}x{t.GetAttribute("rowspan") ?? "1"}")), "merged cells span rows and columns");
        s.Check(cells[0].GetAttribute("style")!.Contains("border-left:0.75pt solid #000000") && cells[0].GetAttribute("style")!.Contains("background-color:#FFFF00") && !cells[2].GetAttribute("style")!.Contains("border"), "borders and shading stay on their own cells", cells[0].OuterHtml);
        s.Equal("133,133,133", string.Join(",", dom.QuerySelector("table")!.QuerySelectorAll("col").Select(e => e.GetAttribute("width"))), "column widths are kept");
        s.Equal("rtl", dom.QuerySelectorAll("table")[1].GetAttribute("dir"), "right-to-left table keeps its column order");
        var inner = Read(Head + @"\trowd\cellx4000\cellx8000\pard\plain\intbl outer\cell\pard\intbl\itap2 in1\nestcell in2\nestcell{\*\nesttableprops\trowd\cellx1000\cellx2000\nestrow}{\nonesttables\par}\pard\intbl\itap1 tail\cell\row\pard end\par}");
        s.Equal("in1in2", Samples.Dom(inner.Html).QuerySelector("td table tr")?.TextContent, "nested table stays inside its cell");
    }

    static void Pictures(Suite s)
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }.Concat(Samples.Noise(300, 5)).ToArray();
        var body = Head + @"\pard\plain\f0 one {\*\shppict{\pict{\*\picprop{\sp{\sn a}{\sv ff}}}\pngblip\picwgoal1500\pichgoal750 " + Hex(Samples.Pixel) + @"}}{\nonshppict{\pict\wmetafile8 0102030405060708090a}} two \par ";
        var rtf = Encoding.Latin1.GetBytes(body + @"{\pict\jpegblip\picw10\pich10\bin" + jpeg.Length + " ").Concat(jpeg).Concat(Encoding.Latin1.GetBytes(@"} three {\pict\emfblip 0102030405060708090a}\par}")).ToArray();
        var raw = new RawMessage { Native = BodyFormat.RichText, Rtf = rtf };
        var c = Samples.Formats.Read(Samples.Key, raw);
        s.Equal("picture1.png:True, picture2.jpg:True, picture3.emf:False", string.Join(", ", c.Attachments.Select(a => $"{a.Name}:{a.Inline}")), "each picture is listed once, and a metafile stays a file");
        s.Check(Samples.Formats.Attachment(raw, c.Attachments[0].Id)!.SequenceEqual(Samples.Pixel) && Samples.Formats.Attachment(raw, c.Attachments[1].Id)!.SequenceEqual(jpeg), "picture bytes are the originals, hex and binary");
        var first = Samples.Dom(c.Html).QuerySelector("p")!;
        s.Check(first.TextContent.Trim() == "one  two" && first.QuerySelector("img") is { } img && img.GetAttribute("width") == "100" && img.GetAttribute("height") == "50", "picture sits at its place in the text at its size", c.Html);
        s.Check(Samples.Formats.Render(c, new()).Html.Contains($"src=\"{RenderedMessage.PartPrefix}{c.Attachments[1].Id}\""), "picture is addressed by its attachment id when shown");
    }

    static void Hostile(Suite s)
    {
        string[] bad = ["", "{", @"{\rtf1", @"{\rtf1 " + new string('{', 50_000), @"{\rtf1\ansi open {\b never closed", @"{\rtf1 \u-1 \'zz \'e \bin-5 \par}}}}", @"{\rtf1{\pict\pngblip 0}{\pict", "not rtf", @"{\rtf1{\fonttbl{\f0;}}\f99\fs-20\li999999999 x\par}"];
        var clock = Stopwatch.StartNew();
        int failures = 0;
        foreach (var rtf in bad) try { Samples.Formats.Render(Read(rtf), new()); } catch (Exception e) { failures++; Console.WriteLine(e); }
        s.Equal(0, failures, "damaged RTF never throws");
        s.Check(clock.Elapsed.TotalSeconds < 20, "damaged RTF is given up in reasonable time", clock.Elapsed.ToString());
        s.Check(Read("not rtf").Problem != null, "unreadable RTF is reported");
        s.Check(Read(@"{\rtf1\ansi <img src=x onerror=alert(1)>\par}").Html.Contains("&lt;img"), "markup typed in RTF stays text");

        var large = new StringBuilder(Head);
        for (int i = 0; i < 3000; i++) large.Append(@"\pard\plain\f0\fs22 Paragraph {\b ").Append(i).Append(@"} with ordinary text in it\par ");
        clock.Restart();
        var c = Read(large + "}");
        s.Metric("native RTF, 3,000 paragraphs", $"{clock.Elapsed.TotalMilliseconds:N0} ms");
        s.Check(c.Problem == null && Samples.Dom(c.Html).QuerySelectorAll("p").Length == 3000, "a long native document converts completely", c.Problem);
    }
}
