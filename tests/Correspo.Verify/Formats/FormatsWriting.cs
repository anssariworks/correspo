using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using MimeKit;

namespace Correspo.Verify;

/// <summary>Outgoing MIME, read back with an independent parse, plus pasting and plain text.</summary>
public sealed class FormatsWritingChecks : IChecks
{
    public string Area => "Formats writing";
    public int Minimum => 54;

    public Task RunAsync(Suite suite) => Task.Run(() => { Encoding_(suite); Injection(suite); RoundTrip(suite); Word(suite); Sheets(suite); PlainTexts(suite); });

    static readonly OutgoingMessage Simple = new() { From = new("Lina Haddad", "lina@studio.example"), To = [new("Omar", "omar@studio.example")], Subject = "Proof", Html = "<p>Hi <b>there</b></p>", InternetMessageId = "<m1@studio.example>", Date = new(2026, 3, 4, 9, 5, 0, TimeSpan.FromHours(4)) };
    static MimeMessage Load(byte[] bytes) => MimeMessage.Load(new MemoryStream(bytes));
    static string Source(OutgoingMessage message) => Encoding.UTF8.GetString(Samples.Formats.Encode(message));
    static byte[] Data(MimeEntity part) { using var memory = new MemoryStream(); ((MimePart)part).Content!.DecodeTo(memory); return memory.ToArray(); }
    static (DraftAttachment, byte[]) File(string name, string type, byte[] bytes, string? cid = null, AttachmentKind kind = AttachmentKind.File, string? url = null) =>
        (new DraftAttachment(Guid.NewGuid().ToString("N"), name, type, bytes.Length, "", cid != null, cid, null, kind, url), bytes);

    static void Encoding_(Suite s)
    {
        var logo = Samples.Pixel;
        var pdf = Samples.Noise(70_001, 8);
        var full = Simple with
        {
            From = new("استوديو كوف", "studio@studio.example"), Sender = new("Lina", "lina@studio.example"), Cc = [new("Sara, Editor", "sara@studio.example")], Subject = "مراجعة التقرير | AR26 – " + new string('x', 200),
            InReplyTo = "p1@studio.example", References = ["<r0@studio.example>", "p1@studio.example"], Importance = Importance.High, Sensitivity = Sensitivity.Confidential, ReadReceipt = true, DeliveryReceipt = true,
            Html = "<p dir=rtl>مرحبا</p><img src='cid:logo@x' width=10><ol><li>one</li></ol><a href='https://site.example/a'>site</a>",
            Attachments = [File("التقرير النهائي.pdf", "application/pdf", pdf), File("logo.png", "image/png", logo, "logo@x"), File("removed.png", "image/png", [9], "unused@x")],
            Calendar = "BEGIN:VCALENDAR\nMETHOD:REQUEST\nEND:VCALENDAR", CalendarMethod = "request"
        };
        var bytes = Samples.Formats.Encode(full);
        var m = Load(bytes);
        s.Equal("studio@studio.example|استوديو كوف|lina@studio.example", $"{m.From.Mailboxes.Single().Address}|{m.From.Mailboxes.Single().Name}|{m.Sender?.Address}", "From and Sender");
        s.Equal("omar@studio.example|sara@studio.example|Sara, Editor", $"{m.To.Mailboxes.Single().Address}|{m.Cc.Mailboxes.Single().Address}|{m.Cc.Mailboxes.Single().Name}", "To and Cc");
        s.Equal(full.Subject, m.Subject, "a long Arabic subject survives");
        s.Equal(full.Date, m.Date, "date keeps its offset");
        s.Equal("m1@studio.example|p1@studio.example|r0@studio.example p1@studio.example", $"{m.MessageId}|{m.InReplyTo}|{string.Join(' ', m.References)}", "thread identifiers");
        s.Equal("high|1|Company-Confidential", $"{m.Headers[HeaderId.Importance]}|{m.Headers[HeaderId.XPriority]}|{m.Headers[HeaderId.Sensitivity]}", "importance and sensitivity");
        s.Check(new[] { HeaderId.DispositionNotificationTo, HeaderId.ReturnReceiptTo }.All(h => m.Headers[h]?.Trim('<', '>') == "lina@studio.example"), "receipts return to the person sending", m.Headers[HeaderId.DispositionNotificationTo]);
        var mixed = (Multipart)m.Body!;
        var alternative = (Multipart)mixed[0];
        var related = (Multipart)alternative[1];
        s.Equal("multipart/mixed(multipart/alternative(text/plain,multipart/related(text/html,image/png),text/calendar),application/pdf)", Shape(m.Body), "parts are nested the way other mail programs expect");
        s.Equal("مرحبا\r\n\r\n1. one\r\nsite <https://site.example/a>", ((TextPart)alternative[0]).Text.TrimEnd(), "plain alternative is readable and keeps link addresses");
        s.Check(related[1].ContentId == "logo@x" && Data(related[1]).SequenceEqual(logo) && ((TextPart)related[0]).Text.Contains("cid:logo@x"), "inline picture keeps its id and bytes");
        s.Check(mixed.Count == 2 && Data(mixed[1]).SequenceEqual(pdf) && ((MimePart)mixed[1]).FileName == "التقرير النهائي.pdf", "attachment keeps its Arabic name and exact bytes");
        s.Check(!Encoding.UTF8.GetString(bytes).Contains("removed.png"), "a picture deleted from the text isn't sent unseen");
        s.Check(alternative[2]!.ContentType.Parameters["method"] == "REQUEST" && ((TextPart)alternative[2]).Text.StartsWith("BEGIN:VCALENDAR\r\n"), "invitation names its method");
        s.Check(bytes.All(b => b < 128) && Encoding.ASCII.GetString(bytes).Split("\r\n").All(l => l.Length <= 998 && !l.Contains('\n')), "output is 7-bit with proper line ends and lengths");

        s.Equal("multipart/alternative(text/plain,text/html)", Shape(Load(Samples.Formats.Encode(Simple)).Body), "simple message has two versions and nothing more");
        s.Equal("text/plain", Shape(Load(Samples.Formats.Encode(Simple with { Format = BodyFormat.PlainText })).Body), "plain text message has only text");
        var plainPicture = Load(Samples.Formats.Encode(full with { Format = BodyFormat.PlainText, Calendar = null }));
        s.Equal("logo.png, التقرير النهائي.pdf", string.Join(", ", plainPicture.Attachments.OfType<MimePart>().Select(p => p.FileName)), "a picture in a plain text message becomes a file");
        var pasted = Load(Samples.Formats.Encode(Simple with { Html = $"<img src='data:image/png;base64,{Convert.ToBase64String(logo)}'>" }));
        var picture = pasted.BodyParts.OfType<MimePart>().Single(p => p.ContentType.MimeType == "image/png");
        s.Check(Data(picture).SequenceEqual(logo) && pasted.HtmlBody!.Contains("cid:" + picture.ContentId) && !pasted.HtmlBody.Contains("data:"), "pasted picture data becomes a real part");
        var cloud = Load(Samples.Formats.Encode(Simple with { Html = "<p>x</p><div class='correspo-quote' data-source='q@x'>old</div>", Attachments = [File("Plan.pdf", "", [], null, AttachmentKind.CloudLink, "https://files.example/plan?a=1&b=2")] })).HtmlBody!;
        s.Check(cloud.IndexOf("https://files.example/plan?a=1&amp;b=2") is > 0 and var at && at < cloud.IndexOf("old") && !cloud.Contains("data-source"), "cloud link goes above the history and private markers stay home", cloud);
        var generated = Load(Samples.Formats.Encode(Simple with { InternetMessageId = "", Date = default }));
        s.Check(generated.MessageId!.EndsWith("@correspo.invalid") && Math.Abs((generated.Date - DateTimeOffset.Now).TotalMinutes) < 2, "missing id and date are supplied without naming the computer", generated.MessageId);
    }

    static string Shape(MimeEntity? part) => part is Multipart m ? $"{m.ContentType.MimeType}({string.Join(",", m.Select(Shape))})" : part!.ContentType.MimeType;

    static void Injection(Suite s)
    {
        const string evil = "x\r\nBcc: spy@studio.example\r\n\r\nbody";
        var source = Source(Simple with
        {
            Subject = evil, From = new(evil, "lina@studio.example"), To = [new(evil, "omar@studio.example")], InReplyTo = "<a@b>\r\nBcc: spy@studio.example", References = [evil], InternetMessageId = "<a@b\r\nBcc: spy@studio.example>",
            CalendarMethod = "REQUEST\r\nBcc: spy@studio.example", Calendar = "BEGIN:VCALENDAR", Attachments = [File(evil, evil, [1]), File("a.png", "image/png\r\nBcc: spy@studio.example", [1])]
        });
        s.Check(!Regex.IsMatch(source, @"^(resent-)?bcc\s*:", RegexOptions.Multiline | RegexOptions.IgnoreCase), "line breaks can't start a new header anywhere", source);
        string[] addresses = ["", "nobody", "a@b\r\nBcc: spy@studio.example", "a b@studio.example", "a@x.example,b@x.example", "@studio.example"];
        int refused = 0;
        foreach (var address in addresses)
            try { Samples.Formats.Encode(Simple with { To = [new("x", address)] }); }
            catch (MailException e) when (e.Error == MailError.Invalid && (address.Length == 0 || !e.Message.Contains(address))) { refused++; }
        s.Equal(addresses.Length, refused, "unusable addresses stop the message and aren't repeated in the error");

        var inner = Samples.Bytes("From: a@studio.example\nBcc: hidden@studio.example\nSubject: Old\nMIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=x\n\n--x\nContent-Type: message/rfc822\n\nFrom: b@studio.example\nBcc: deeper@studio.example\nSubject: Older\nContent-Type: message/rfc822\n\nFrom: c@studio.example\nBcc: deepest@studio.example\nSubject: Oldest\n\ntext\n--x--\n");
        var nested = Source(Simple with { Attachments = [File("Old.eml", "message/rfc822", inner, null, AttachmentKind.Message)] });
        s.Check(nested.Contains("Subject: Oldest") && !nested.Contains("Bcc", StringComparison.OrdinalIgnoreCase) && !nested.Contains("deepest"), "attached messages lose their blind copies at every level", nested);
        var hostile = Load(Samples.Formats.Encode(Simple with { Html = "<p onclick=pwn()>x</p><script>pwn()</script>" }));
        s.Check(!hostile.HtmlBody!.Contains("pwn") && hostile.TextBody!.Trim() == "x", "outgoing markup is sanitised too");
    }

    static void RoundTrip(Suite s)
    {
        byte[][] files = [[], [0], Samples.Noise(1_000_001, 9), Samples.Bytes("From: line\n.\n\ntext")];
        var sent = Samples.Formats.Encode(Simple with { Html = "<p dir=rtl>تمت <b>الموافقة</b></p>", Attachments = [.. files.Select((f, i) => File($"ملف {i}.bin", "application/octet-stream", f))] });
        var raw = new RawMessage { Mime = sent };
        var c = Samples.Formats.Read(Samples.Key, raw);
        s.Equal("ملف 0.bin,ملف 1.bin,ملف 2.bin,ملف 3.bin", string.Join(",", c.Attachments.Select(a => a.Name)), "Arabic file names survive a round trip");
        s.Check(c.Attachments.Select((a, i) => Samples.Formats.Attachment(raw, a.Id)?.SequenceEqual(files[i]) == true).All(ok => ok), "attachment bytes survive a round trip exactly");
        s.Check(c.Problem == null && Samples.Dom(c.Html).QuerySelector("p[dir=rtl] > b")?.TextContent == "الموافقة", "formatted Arabic survives a round trip", c.Html);
    }

    // ---- Paste ----

    const string WordPage = """
        <html xmlns:o="urn:schemas-microsoft-com:office:office"><head><meta charset=utf-8><style><!--
        p.MsoNormal {margin:0in;font-size:11.0pt;font-family:"Calibri",sans-serif;}
        p.MsoListParagraph {margin-left:.5in;font-size:11.0pt;font-family:"Calibri",sans-serif;}
        @list l0:level1 {mso-level-tab-stop:none;} @list l0:level2 {mso-level-number-format:alpha-lower;} @list l1:level1 {mso-level-number-format:bullet; mso-level-text:\F0B7;}
        --></style></head><body lang=EN-US><!--StartFragment-->
        <p class=MsoNormal><b>مقدمة Intro<o:p></o:p></b></p>
        <p class=MsoListParagraph style='text-indent:-.25in;mso-list:l0 level1 lfo1'><![if !supportLists]><span><span style='mso-list:Ignore'>1.<span style='font:7.0pt "Times New Roman"'>&nbsp;&nbsp; </span></span></span><![endif]>First <span style='color:red'>red</span><o:p></o:p></p>
        <p class=MsoListParagraph style='margin-left:1.0in;text-indent:-.25in;mso-list:l0 level2 lfo1'><![if !supportLists]><span><span style='mso-list:Ignore'>a.<span>&nbsp; </span></span></span><![endif]>Nested</p>
        <p class=MsoListParagraph style='text-indent:-.25in;mso-list:l0 level1 lfo1'><![if !supportLists]><span><span style='mso-list:Ignore'>2.<span>&nbsp; </span></span></span><![endif]>Second</p>
        <p class=MsoNormal>Break</p>
        <p class=MsoListParagraph style='text-indent:-.25in;mso-list:l0 level1 lfo1'><![if !supportLists]><span><span style='mso-list:Ignore'>3.<span>&nbsp; </span></span></span><![endif]>Third</p>
        <p class=MsoListParagraph style='text-indent:-.25in;mso-list:l1 level1 lfo2'><![if !supportLists]><span style='font-family:Symbol'><span style='mso-list:Ignore'>·<span>&nbsp; </span></span></span><![endif]>Bullet</p>
        <!--EndFragment--></body></html>
        """;

    /// <summary>A CF_HTML payload as Windows delivers it, with offsets counted in UTF-8 bytes.</summary>
    static string Clipboard(string before, string fragment, string after)
    {
        const string head = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        int Size(string text) => Encoding.UTF8.GetByteCount(text);
        int start = string.Format(head, 0, 0, 0, 0).Length, from = start + Size(before), to = from + Size(fragment);
        return string.Format(head, start, to + Size(after), from, to) + before + fragment + after;
    }

    static string Outline(IElement list) => $"{list.LocalName}{list.GetAttribute("start")}{list.GetAttribute("type")}[{string.Join(",", list.Children.Select(li => string.Concat(li.ChildNodes.Where(n => n is not IElement { LocalName: "ol" or "ul" }).Select(n => n.TextContent)).Trim() + string.Concat(li.Children.Where(e => e.LocalName is "ol" or "ul").Select(Outline))))}]";
    static string Outlines(string html) => string.Join(" ", Samples.Dom(html).Body!.Children.Where(e => e.LocalName is "ol" or "ul").Select(Outline));

    static void Word(Suite s)
    {
        var keep = Samples.Formats.CleanPaste(WordPage, PasteMode.KeepSource);
        s.Equal("ol[First red,ola[Nested],Second] ol3[Third] ul[Bullet]".Replace(",ola", "ola"), Outlines(keep), "Word paragraphs become nested lists that carry on counting");
        s.Check(keep.Contains("<ol style=\"margin-top: 0; margin-bottom: 0\">") && keep.Contains("font-size: 11pt") && keep.Contains("#FF0000") && !Regex.IsMatch(keep, "mso|Mso|<o:|text-indent|StartFragment|&nbsp;"), "keeping the source keeps fonts and drops Office leftovers", keep);
        var merge = Samples.Formats.CleanPaste(WordPage, PasteMode.Merge);
        s.Check(Outlines(merge) == Outlines(keep) && merge.Contains("<b>مقدمة Intro</b>") && !Regex.IsMatch(merge, "font|color|margin"), "merging keeps structure and emphasis only", merge);
        s.Equal("مقدمة Intro\n1. First red\n   a. Nested\n2. Second\nBreak\n3. Third\n• Bullet", Samples.Formats.PlainText(Samples.Formats.CleanPaste(WordPage, PasteMode.TextOnly)), "text only keeps the numbers as text");
        s.Check(!Samples.Formats.CleanPaste(WordPage, PasteMode.TextOnly).Contains("<b>"), "text only has no formatting");

        var skipped = "<p class=MsoListParagraph style='mso-list:l0 level2 lfo9'><span style='mso-list:Ignore'>b) </span>Deep</p>";
        var gap = Samples.Dom(Samples.Formats.CleanPaste(skipped, PasteMode.KeepSource));
        s.Check(gap.QuerySelector("ol > li > ol[start='2'] > li")?.TextContent == "Deep", "a list that starts at level two keeps its level and number", gap.Body!.InnerHtml);
        var arabic = Samples.Dom(Samples.Formats.CleanPaste("<p class=MsoListParagraph dir=RTL style='mso-list:l0 level1 lfo1'><span style='mso-list:Ignore'>٣.</span>بند</p>", PasteMode.KeepSource));
        s.Check(arabic.QuerySelector("ol[start='3'][dir=rtl] > li")?.TextContent == "بند", "Arabic numbering and direction are read", arabic.Body!.InnerHtml);
        var heading = Samples.Dom(Samples.Formats.CleanPaste("<h2 style='mso-list:l0 level1 lfo1'><span style='mso-list:Ignore'>1.</span>Title</h2>", PasteMode.KeepSource));
        s.Equal("Title", heading.QuerySelector("ol > li > h2")?.TextContent, "a numbered heading stays a heading");
        var slides = "<div style='margin-left:.38in'><span style='mso-special-format:bullet'>•</span><span>Top</span></div><div style='margin-left:.88in'><span style='mso-special-format:bullet'>•</span><span>Under</span></div>";
        s.Equal("ul[Topul[Under]]", Outlines(Samples.Formats.CleanPaste(slides, PasteMode.Merge)), "PowerPoint bullets nest by indent");
    }

    static void Sheets(Suite s)
    {
        const string before = "<html xmlns:x=\"urn:schemas-microsoft-com:office:excel\"><head><style><!-- td {color:black;font-family:\"Aptos Narrow\";vertical-align:bottom;} .xl65 {font-weight:700;color:white;border:.5pt solid windowtext;background:#1F4E78;} .xl66 {text-align:right;mso-number-format:\"0\";} --></style></head><body>قبل<table border=0 style='border-collapse:collapse'>";
        const string rows = "<col width=64><tr height=20><td class=xl65 width=64>بند</td><td class=xl65>Amount</td></tr><tr><td>Fees</td><td class=xl66>1,250</td></tr>";
        var payload = Clipboard(before, rows, "</table>after</body></html>");
        var html = Samples.Formats.CleanPaste(payload, PasteMode.KeepSource);
        var dom = Samples.Dom(html);
        s.Equal("بند|Amount|Fees|1,250", string.Join("|", dom.QuerySelectorAll("table td").Select(c => c.TextContent)), "Excel cells keep their table");
        s.Check(!html.Contains("قبل") && !html.Contains("after"), "text outside the copied fragment is dropped, counted in bytes", html);
        s.Check(dom.QuerySelector("td")!.GetAttribute("style") is { } head && head.Contains("#1F4E78") && head.Contains("#FFFFFF") && head.Contains("0.5pt solid #000000") && dom.QuerySelectorAll("td")[3].GetAttribute("style")!.Contains("text-align: right"), "Excel class rules move onto the cells", html);
        var merged = Samples.Formats.CleanPaste(payload, PasteMode.Merge);
        s.Check(merged.Contains("<b>بند</b>") && merged.Contains("0.5pt solid") && !merged.Contains("1F4E78"), "merged table keeps borders and loses shading", merged);
        s.Equal("بند\tAmount\nFees\t1,250", Samples.Formats.PlainText(Samples.Formats.CleanPaste(payload, PasteMode.TextOnly)), "table pastes as tabbed text");
        s.Equal(2, Samples.Dom(Samples.Formats.CleanPaste("<td>a</td><td>b</td>", PasteMode.KeepSource)).QuerySelectorAll("table tr td").Length, "loose cells get a table");

        var web = Samples.Formats.CleanPaste(Clipboard("<html><body>\r\n<!--StartFragment-->", "<a href='https://a.example'>Link</a> and <span style='color:rgb(0,0,255)' onclick='pwn()'>blue</span><script>pwn()</script>", "<!--EndFragment-->\r\n</body></html>"), PasteMode.KeepSource);
        s.Equal("<a href=\"https://a.example\">Link</a> and <span style=\"color: #0000FF\">blue</span>", web, "browser text stays inline and is sanitised");
        string[] broken = ["", "   ", "Version:0.9", "Version:0.9\r\nStartHTML:99999\r\nEndHTML:5\r\nStartFragment:-1\r\nEndFragment:77\r\n<b>x</b>", "Version:1.0\r\nStartHTML:abc\r\n<!--EndFragment--><p>x</p><!--StartFragment-->", "<!--StartFragment-->", "<"];
        int thrown = 0;
        foreach (var text in broken) foreach (var mode in Enum.GetValues<PasteMode>()) try { Samples.Formats.CleanPaste(text, mode); } catch (Exception e) { thrown++; Console.WriteLine(e); }
        s.Equal(0, thrown, "a damaged clipboard never throws");
        s.Equal("<b>x</b>", Samples.Formats.CleanPaste(broken[3], PasteMode.KeepSource), "wrong clipboard offsets fall back to the markup");
        s.Equal("a <b>bold</b> word", Samples.Formats.CleanPaste("a <span style='font-weight:700;font-size:20pt'>bold</span> word", PasteMode.Merge), "styled bold becomes real bold when merged");
        const string piece = "<div class='correspo-quote' style='text-align:start'>Kindly find</div><ol><li><div class='correspo-quote'>First</div></li></ol>", whole = "<div class='correspo-quote' data-source='a@b.example'><div style='border-top:solid #E1E1E1 1.0pt'><p><b>From:</b> Nora</p></div><p>Hello</p></div>";
        foreach (var mode in new[] { PasteMode.KeepSource, PasteMode.Merge })
        {
            var own = Samples.Formats.CleanPaste(piece, mode); s.Check(!own.Contains("correspo-quote") && own.Contains("Kindly find") && own.Contains("First"), "text copied out of an answer is the writer's own, " + mode, own);
            s.Check(Samples.Formats.CleanPaste(whole, mode).Contains("correspo-quote"), "a whole quoted email that was copied stays one, " + mode);
        }
        s.Equal("one &lt;line&gt;", Samples.Formats.CleanPaste("<p style='color:red'>one &lt;line&gt;</p>", PasteMode.TextOnly), "a single line pastes inline");
    }

    static void PlainTexts(Suite s)
    {
        void Text(string html, string expected, string id) => s.Equal(expected, Samples.Formats.PlainText(html), id);
        Text("<p>One<br>two</p><p>Three</p>", "One\ntwo\n\nThree", "paragraphs and line breaks");
        Text("<div>a</div><div><br></div><div>b</div>", "a\n\nb", "blank line between blocks");
        Text("<ol start=4 type=i><li>x<ul><li>y</li></ul></li><li value=9><p>z</p></li></ol>", "iv. x\n    • y\nix. z", "list markers");
        Text("<table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td></td><td>3</td></tr></table>", "A\tB\n1\t\t3", "table tabs");
        Text("<pre>a\n  b</pre> c   d\n e &amp; &lt;f&gt;&nbsp;g", "a\n  b\n\nc d e & <f> g", "white space and entities");
        Text("<style>p{}</style><p style='display:none'>preheader</p><script>x</script>shown", "shown", "hidden content is left out");
        Text("<p>مرحبا <b>بكم</b>، AR26</p>", "مرحبا بكم، AR26", "Arabic text keeps its spacing");
    }
}
