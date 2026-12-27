using System.Text;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Correspo.Formats;
using MimeKit.Tnef;

namespace Correspo.Verify;

/// <summary>Fictional messages, written out by hand so the expected result never comes from the code under test.</summary>
static class Samples
{
    public static readonly MessageKey Key = new("desk", "42");
    public static readonly MessageFormats Formats = new();
    public static readonly byte[] Pixel = Convert.FromHexString("89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000d49444154789c63f8cfc0f01f0005000201a5a5a5a50000000049454e44ae426082");

    public static MessageContent Read(string mime) => Formats.Read(Key, Raw(mime));
    public static RawMessage Raw(string mime) => new() { Mime = Bytes(mime) };
    public static byte[] Bytes(string mime) => Encoding.UTF8.GetBytes(mime.ReplaceLineEndings("\r\n"));
    public static string Arabic1256(string text) => Convert.ToBase64String(Encoding.GetEncoding(1256).GetBytes(text));
    public static string Utf8(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
    public static byte[] Noise(int length, int seed) { var bytes = new byte[length]; new Random(seed).NextBytes(bytes); return bytes; }
    public static string Lines(byte[] bytes) => Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks);
    public static IHtmlDocument Dom(string html) => new HtmlParser().ParseDocument(html);
    public static MessageContent Html(string html, params AttachmentInfo[] files) => new() { Key = Key, Html = html, Attachments = files };

    /// <summary>A real winmail.dat with a compressed RTF body.</summary>
    public static byte[] Tnef(string rtf, string name, byte[] file, bool nested = false)
    {
        using var memory = new MemoryStream();
        using (var tnef = new TnefWriter(memory, 1256, 7, true))
        {
            tnef.WriteAttribute(TnefAttributeTag.MessageClass, "IPM.Note");
            using (var properties = tnef.OpenPropertyWriter(TnefAttributeTag.MapiProperties))
            {
                properties.WritePropertyTag(TnefPropertyTag.SubjectW);
                properties.WriteValue("Design route 03");
                properties.WritePropertyTag(TnefPropertyTag.RtfCompressed);
                using var body = properties.OpenRtfCompressedStream(true);
                body.Write(Encoding.Latin1.GetBytes(rtf));
            }
            tnef.WriteAttribute(TnefAttributeTag.AttachRenderData, new byte[] { 1, 0, 255, 255, 255, 255, 0, 0, 0, 0, 0, 0, 0, 0 });
            tnef.WriteAttribute(TnefAttributeTag.AttachData, file);
            using (var properties = tnef.OpenPropertyWriter(TnefAttributeTag.Attachment))
            {
                properties.WritePropertyTag(TnefPropertyTag.AttachLongFilenameW);
                properties.WriteValue(name);
                properties.WritePropertyTag(TnefPropertyTag.AttachMethod);
                properties.WriteValue(1);
            }
            tnef.Flush();
        }
        return memory.ToArray();
    }

    public static string Winmail(byte[] tnef, string text = "Plain version") => $"""
        From: lina@studio.example
        Subject: Rich
        MIME-Version: 1.0
        Content-Type: multipart/mixed; boundary=x

        --x
        Content-Type: text/plain; charset=us-ascii

        {text}
        --x
        Content-Type: application/ms-tnef; name="winmail.dat"
        Content-Transfer-Encoding: base64
        Content-Disposition: attachment; filename="winmail.dat"

        {Lines(tnef)}
        --x--
        """;
}

public sealed class FormatsReadingChecks : IChecks
{
    public string Area => "Formats reading";
    public int Minimum => 52;

    public Task RunAsync(Suite suite) => Task.Run(() =>
    {
        Structure(suite);
        Characters(suite);
        Damage(suite);
        Outlook(suite);
        MapiParts(suite);
        Speed(suite);
    });

    static void Structure(Suite s)
    {
        var file = Samples.Noise(100_003, 1);
        var other = Samples.Noise(4_001, 2);
        var nested = "From: omar@studio.example\r\nTo: lina@studio.example\r\nSubject: Earlier proof\r\nMessage-ID: <old@studio.example>\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nThe earlier text.\r\n";
        const string invitation = "BEGIN:VCALENDAR\r\nMETHOD:REQUEST\r\nEND:VCALENDAR";
        var mime = $"""
            From: Lina <lina@studio.example>
            Subject: Design route 03
            X-Check: header block
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary=outer

            --outer
            Content-Type: multipart/alternative; boundary=alt

            --alt
            Content-Type: text/plain; charset=utf-8

            The plain alternative
            --alt
            Content-Type: multipart/related; boundary=rel

            --rel
            Content-Type: text/html; charset=utf-8

            <html><body><p>The <b>rich</b> alternative</p><img src="cid:logo%40studio.example"></body></html>
            --rel
            Content-Type: image/png; name=logo.png
            Content-ID: <logo@studio.example>
            Content-Transfer-Encoding: base64

            {Samples.Lines(Samples.Pixel)}
            --rel
            Content-Type: image/png; name=stray.png
            Content-ID: <stray@studio.example>
            Content-Disposition: inline
            Content-Transfer-Encoding: base64

            {Samples.Lines(other)}
            --rel--
            --alt
            Content-Type: text/calendar; charset=utf-8; method=REQUEST

            {invitation}
            --alt--
            --outer
            Content-Type: application/pdf
            Content-Transfer-Encoding: base64
            Content-Disposition: attachment; filename="Proof v3.pdf"

            {Samples.Lines(file)}
            --outer
            Content-Type: message/rfc822

            {nested}
            --outer--
            """;
        var raw = Samples.Raw(mime);
        var c = Samples.Formats.Read(Samples.Key, raw);
        AttachmentInfo Named(string name) => c.Attachments.Single(a => a.Name == name);
        s.Equal(Samples.Key, c.Key, "content carries the key it was read for");
        s.Equal(BodyFormat.Html, c.Native, "HTML is chosen over plain text");
        s.Check(c.Html.Contains("<b>rich</b>") && c.Html.Contains("cid:logo%40studio.example"), "original markup and cid reference are kept", c.Html);
        s.Equal("The rich alternative", c.Text, "text follows the body the reader sees");
        s.Equal(invitation, c.Calendar?.Trim(), "invitation is captured exactly");
        s.Equal("logo.png, stray.png, Proof v3.pdf, Earlier proof.eml", string.Join(", ", c.Attachments.Select(a => a.Name)), "every file is listed once and the invitation isn't one");
        s.Check(Named("logo.png") is { Inline: true, ContentId: "logo@studio.example" }, "image shown by the body is inline");
        s.Check(!Named("stray.png").Inline, "image the body doesn't show is a file, whatever its disposition");
        s.Check(Samples.Formats.Attachment(raw, Named("Proof v3.pdf").Id)!.SequenceEqual(file), "attachment bytes are exact");
        s.Equal((long)file.Length, Named("Proof v3.pdf").Size, "attachment size is the decoded size");
        s.Check(Samples.Formats.Attachment(raw, Named("stray.png").Id)!.SequenceEqual(other) && Samples.Formats.Attachment(raw, Named("logo.png").Id)!.SequenceEqual(Samples.Pixel), "neighbouring images keep their own bytes");
        s.Check(Named("Earlier proof.eml") is { Kind: AttachmentKind.Message, ContentType: "message/rfc822" }, "attached message is a message");
        var inner = Encoding.UTF8.GetString(Samples.Formats.Attachment(raw, Named("Earlier proof.eml").Id)!);
        s.Equal(nested.TrimEnd(), inner.TrimEnd(), "attached message keeps its bytes");
        s.Check(Samples.Formats.Attachment(raw, "9-9") == null, "unknown attachment id gives null");
        s.Check(c.Problem == null && c.InternetHeaders!.StartsWith("From: Lina") && c.InternetHeaders.EndsWith("boundary=outer"), "headers stop at the body and a sound message reports no problem", c.Problem);

        var parts = Samples.Read("""
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary=x

            --x
            Content-Type: text/html

            <p>Before</p>
            --x
            Content-Type: text/plain; charset=utf-8

            After <the> picture
            --x
            Content-Type: text/csv

            a,b
            --x--
            """);
        s.Equal("Before\n\nAfter <the> picture", parts.Text, "text after the first part is still shown");
        s.Equal("attachment 1.csv", parts.Attachments.Single().Name, "a data file without a name gets one");

        var flowed = Samples.Read("Content-Type: text/plain; charset=utf-8; format=flowed\n\nThis line is \ncontinued.\nNew line\n\nمرحبا بكم في AR26\n");
        s.Equal(BodyFormat.PlainText, flowed.Native, "plain text is reported as plain text");
        s.Equal("This line is continued.\nNew line\n\nمرحبا بكم في AR26", flowed.Text.TrimEnd(), "flowed lines are joined");
        s.Equal("<div>This line is continued.</div><div>New line</div><div><br></div><div dir=\"rtl\">مرحبا بكم في AR26</div>", flowed.Html, "each plain line gets its own direction");

        var located = Samples.Read($"""
            MIME-Version: 1.0
            Content-Type: multipart/related; boundary=x

            --x
            Content-Type: text/html

            <p>Page</p><img src="pictures/a.png">
            --x
            Content-Type: image/png
            Content-Location: pictures/a.png
            Content-Transfer-Encoding: base64

            {Samples.Lines(Samples.Pixel)}
            --x--
            """);
        s.Check(located.Attachments.Single().Inline && Samples.Formats.Render(located, new()).Html.Contains(RenderedMessage.PartPrefix + located.Attachments[0].Id), "picture found by location is shown inline");
    }

    static void Characters(Suite s)
    {
        const string arabic = "تمت الموافقة على الفصل المالي، شكرًا لكم";
        string Body(string type, string base64) => Samples.Read($"Content-Type: {type}\nContent-Transfer-Encoding: base64\n\n{base64}\n").Text;
        s.Equal(arabic, Body("text/plain; charset=windows-1256", Samples.Arabic1256(arabic)), "windows-1256 is decoded");
        s.Equal(arabic, Body("text/plain; charset=windows-1256", Samples.Utf8(arabic)), "UTF-8 labelled windows-1256 is recognised");
        s.Equal(arabic, Body("text/plain; charset=utf-8", Samples.Arabic1256(arabic)), "windows-1256 labelled UTF-8 is recognised");
        s.Equal(arabic, Body("text/plain; charset=iso-8859-1", Samples.Arabic1256(arabic)), "windows-1256 labelled Latin-1 is recognised");
        s.Equal(arabic, Body("text/plain", Samples.Arabic1256(arabic)), "unlabelled windows-1256 is recognised");
        s.Equal("Café Müller, déjà vu", Body("text/plain; charset=iso-8859-1", Convert.ToBase64String(Encoding.Latin1.GetBytes("Café Müller, déjà vu"))), "accented Latin text isn't mistaken for Arabic");
        s.Equal(arabic, Body("text/html", Samples.Arabic1256($"<html><head><meta http-equiv=\"Content-Type\" content=\"text/html; charset=windows-1256\"></head><body>{arabic}</body></html>")), "a character set named only in the HTML is used");
        s.Equal(arabic, Body("text/plain; charset=x-made-up", Samples.Utf8(arabic)), "an unknown character set name doesn't stop decoding");

        string Name(string header) => Samples.Read("Content-Type: application/pdf\nContent-Transfer-Encoding: base64\n" + header + "\n\nAQID\n").Attachments.Single().Name;
        s.Equal("التقرير السنوي.pdf", Name("Content-Disposition: attachment; filename*=UTF-8''" + Uri.EscapeDataString("التقرير السنوي.pdf")), "RFC 2231 Arabic file name");
        s.Equal("التقرير.pdf", Name("Content-Disposition: attachment; filename=\"=?windows-1256?B?" + Samples.Arabic1256("التقرير.pdf") + "?=\""), "RFC 2047 Arabic file name");
        var eightBit = Encoding.GetEncoding(1256).GetBytes("Content-Type: application/pdf\r\nContent-Disposition: attachment; filename=\"ملف.pdf\"\r\n\r\nx");
        s.Equal("ملف.pdf", Samples.Formats.Read(Samples.Key, new RawMessage { Mime = eightBit }).Attachments.Single().Name, "raw 8-bit Arabic file name");
        s.Equal("invoice-fdp.exe", Name("Content-Disposition: attachment; filename*=UTF-8''" + Uri.EscapeDataString("..\\..\\invoice-\u202Efdp.exe")), "a disguised file name shows its real extension and no path");
    }

    static void Damage(Suite s)
    {
        byte[][] garbage = [[], [0], [0xFF, 0xFE, 0x00], Samples.Noise(5000, 3), Samples.Bytes("no headers at all"), Samples.Bytes("Content-Type: multipart/mixed\n\n--x\n--x--"),
            Samples.Bytes("Content-Type: text/html; charset=\"\"\nContent-Transfer-Encoding: base64\n\n!!!!====%%%%"), Samples.Bytes("Content-Type: multipart/related; boundary=\"\"\n\n--\n\n----"),
            Samples.Bytes("Content-Type: application/ms-tnef\nContent-Transfer-Encoding: base64\n\neJ8+IgEGkAgABAAAAAAA"), Samples.Bytes("Content-Type: message/rfc822\n\nContent-Type: message/rfc822\n\n"),
            Samples.Bytes("Content-Type: text/rtf\n\n{\\rtf1 {{{{{ \\bin99999999 \\u999999999"), Samples.Bytes("Subject: " + new string('a', 300_000) + "\n\nbody")];
        int thrown = 0;
        foreach (var bytes in garbage)
            try { var c = Samples.Formats.Read(Samples.Key, new RawMessage { Mime = bytes }); Samples.Formats.Render(c, new()); Samples.Formats.Attachment(new RawMessage { Mime = bytes }, "1"); }
            catch (Exception e) { thrown++; Console.WriteLine(e); }
        s.Equal(0, thrown, "malformed messages never throw");
        // Word starts a table cell with an empty paragraph, and the text after it with a space. That took a whole chain for damaged.
        var cell = Samples.Formats.Read(Samples.Key, new RawMessage { Mime = Samples.Bytes("Content-Type: text/html; charset=utf-8\n\n<table><tr><td><p class=\"MsoNormal\"><o:p>&nbsp;</o:p></p> after</td><td> <br> next</td></tr></table>") });
        s.Check(cell.Problem == null && cell.Html.Contains("after") && Samples.Formats.PlainText(cell.Html).Contains("next"), "a table cell that begins with an empty line of Word is read", cell.Problem);
        foreach (string start in (string[])["<table><tr><td><p>&nbsp;</p> x", "<table><tr><td> <div> </div> x", "<ul><li> <p></p> x", "<table><tr><td><br> x", "<table><tr><td><table><tr><td> x"]) if (!Samples.Formats.PlainText(start).Contains('x')) s.Check(false, "the words of " + start);
        var letters = Samples.Formats.Read(Samples.Key, new RawMessage { Mime = [.. Samples.Bytes("Content-Type: multipart/mixed; boundary=x\n\n--y\n"), .. Samples.Bytes(new string('Q', 3_000_000))] });
        s.Check(letters.Text.Length <= 70_000 && letters.Html.Length <= 200_000, "a damaged message shows its beginning, not millions of letters", $"{letters.Text.Length} {letters.Html.Length}");
        s.Check(Samples.Formats.Read(Samples.Key, new RawMessage { Mime = [] }).Problem != null, "an empty message reports a problem");

        var cut = Samples.Read("Content-Type: multipart/mixed; boundary=x\n\n--x\nContent-Type: text/plain\n\nReadable part\n--x\nContent-Type: application/pdf; name=a.pdf\nContent-Transfer-Encoding: base64\n\nAQIDBA");
        s.Check(cut.Text == "Readable part" && cut.Problem != null && cut.Attachments.Count == 1, "a message cut off in transit is shown with a warning", cut.Problem);

        var deep = new StringBuilder();
        for (int i = 0; i < 3000; i++) deep.Append($"Content-Type: multipart/mixed; boundary=b{i}\n\n--b{i}\n");
        s.Check(Samples.Read(deep + "Content-Type: text/plain\n\nbottom").Problem != null, "thousands of nested parts are refused, not followed");
        s.Check(Samples.Read("Content-Type: application/pkcs7-mime; name=smime.p7m\nContent-Transfer-Encoding: base64\n\nAQID").Problem!.Contains("encrypted"), "an encrypted message says so");
    }

    static void Outlook(Suite s)
    {
        var file = Samples.Noise(20_000, 4);
        var rtf = @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fswiss Calibri;}{\f1\fswiss\fcharset178 Arial;}}\pard\f0\fs22 Route {\b three} approved\par " + string.Concat(Enumerable.Repeat(@"\pard\rtlpar\qr\f1 \'e3\'d1\'cd\'c8\'c7\par ", 40)) + "}";
        var tnef = Samples.Tnef(rtf, "عرض التصميم.pptx", file);
        int magic = tnef.AsSpan().IndexOf("LZFu"u8);
        s.Check(magic > 0 && BitConverter.ToInt32(tnef, magic - 8) < rtf.Length / 2, "the fixture really holds compressed RTF");
        var raw = Samples.Raw(Samples.Winmail(tnef));
        var c = Samples.Formats.Read(Samples.Key, raw);
        s.Check(c.Native == BodyFormat.RichText && c.Html.Contains("<b>three</b>") && c.Problem == null, "winmail.dat becomes the formatted body", c.Html);
        s.Check(c.Text.StartsWith("Route three approved\nمرحبا\nمرحبا") && !c.Text.Contains("Plain version"), "the plain copy beside winmail.dat isn't repeated", c.Text);
        s.Check(Encoding.Latin1.GetString(c.Rtf!).TrimEnd('\0') == rtf, "decompressed RTF is byte for byte the original");
        s.Equal("عرض التصميم.pptx", string.Join("|", c.Attachments.Select(a => a.Name)), "files inside winmail.dat are listed and the container isn't");
        s.Check(Samples.Formats.Attachment(raw, c.Attachments[0].Id)!.SequenceEqual(file), "file inside winmail.dat keeps its bytes");

        var wrapped = Samples.Formats.Read(Samples.Key, Samples.Raw(Samples.Winmail(Samples.Tnef(FormatsRtfChecks.Encapsulated, "a.bin", [1]))));
        s.Check(wrapped.Native == BodyFormat.Html && wrapped.Html.Contains("مرحبا&nbsp;café"), "HTML inside compressed RTF is reported as HTML", wrapped.Html);

        var broken = tnef[..(tnef.Length / 3)];
        var damaged = Samples.Read(Samples.Winmail([0x78, 0x9F, 0x3E, 0x00, .. broken[4..]]));
        s.Check(damaged.Problem != null && damaged.Text == "Plain version" && damaged.Attachments.Any(a => a.Name == "winmail.dat"), "a damaged winmail.dat leaves the plain text and stays available", damaged.Problem);
    }

    static void MapiParts(Suite s)
    {
        var raw = new RawMessage
        {
            Native = BodyFormat.Html, Html = "<p>Body</p><img src='cid:a@x'>", Text = "Body", InternetHeaders = "X: 1",
            Attachments = [new("1", "a.png", "image/png", 5, false, "<a@x>"), new("2", "b.png", "image/png", 5, true, "b@x")]
        };
        var c = Samples.Formats.Read(Samples.Key, raw);
        s.Equal("True,False", string.Join(",", c.Attachments.Select(a => a.Inline)), "inline flags follow the body, not the store");
        s.Check(c.Native == BodyFormat.Html && c.Html == raw.Html && Samples.Formats.Attachment(raw, "1") == null, "store parts pass through and their bytes stay with the provider");
        var rich = Samples.Formats.Read(Samples.Key, new RawMessage { Native = BodyFormat.RichText, Html = "<p>derived</p>", Rtf = Encoding.Latin1.GetBytes(@"{\rtf1\ansi original\par}") });
        s.Check(rich.Native == BodyFormat.RichText && rich.Text == "original", "RTF the author wrote wins over HTML derived from it", rich.Text);
    }

    static void Speed(Suite s)
    {
        var body = new StringBuilder("<html><head><style>p.MsoNormal{margin:0in;font-size:11pt;font-family:Calibri} td.n{text-align:right;color:#1F497D} .a .b span{color:green}</style></head><body>");
        for (int i = 0; body.Length < 1_000_000; i++)
            body.Append($"<p class=MsoNormal><span style='color:#1F497D'>Paragraph {i} of the chapter</span> <a href='https://site.example/{i}'>link</a></p>").Append(i % 20 == 0 ? $"<table><tr><td class=n>{i}</td><td style='background:#EEEEEE'>قيمة</td></tr></table><img src='https://pixel.example/{i}'>" : "");
        body.Append("</body></html>");
        var raw = Samples.Raw("Content-Type: text/html; charset=utf-8\nContent-Transfer-Encoding: base64\n\n" + Samples.Lines(Encoding.UTF8.GetBytes(body.ToString())));
        Samples.Formats.Render(Samples.Html("<p style='color:red'>warm</p>"), new());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double Lap() { var ms = clock.Elapsed.TotalMilliseconds; clock.Restart(); return ms; }
        var content = Samples.Formats.Read(Samples.Key, raw); double read = Lap();
        var shown = Samples.Formats.Render(content, new()); double render = Lap();
        var quote = Samples.Formats.Quote(new MessageHeader { Key = Samples.Key, FolderId = "inbox" }, content); double quoted = Lap();
        var sent = Samples.Formats.Encode(new OutgoingMessage { From = new("Lina", "lina@studio.example"), To = [new("", "omar@studio.example")], Html = quote }); double encode = Lap();
        s.Metric("1 MB message", $"read {read:N0} ms, render {render:N0} ms, quote {quoted:N0} ms, encode {encode:N0} ms");
        s.Check(shown.BlockedImages == System.Text.RegularExpressions.Regex.Count(body.ToString(), "<img") && shown.Html.Contains("https://site.example/500") && sent.Length > 1_000_000, "a 1 MB message is processed completely");
        s.Check(read < 3000 && render < 4000, "a 1 MB message opens within seconds", $"{read:N0} + {render:N0} ms");

        var expected = Samples.Formats.Render(content, new()).Html.Length;
        var small = Samples.Raw(Samples.Winmail(Samples.Tnef(@"{\rtf1\ansi {\b x} y\par}", "a.bin", [1, 2])));
        int wrong = 0;
        Parallel.For(0, 48, i =>
        {
            var c = Samples.Formats.Read(new("desk", i.ToString()), small);
            if (c.Key.Id != i.ToString() || c.Native != BodyFormat.RichText || !c.Html.Contains("<b>x</b>") || Samples.Formats.Render(c, new()).Key.Id != i.ToString()) Interlocked.Increment(ref wrong);
        });
        s.Equal(0, wrong, "parallel readers get their own message, rich text included");
    }
}
