using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Correspo.Formats;
using Correspo.Graph;
using Correspo.Outgoing;
using Correspo.Verify.OutgoingFakes;
using MimeKit;
using MimeKit.Tnef;
using static Correspo.Verify.OutgoingFakes.People;

namespace Correspo.Verify;

/// <summary>What a person must be able to count on when an email is opened, answered or passed on: no file, no word and no link goes missing without a sign, and nobody hidden is given away.</summary>
public sealed class FormatsRepairsChecks : IChecks
{
    public string Area => "Formats repaired";
    public int Minimum => 75;

    static readonly MessageHeader Header = new() { Key = Samples.Key, FolderId = "inbox", InternetMessageId = "<a.1@studio.example>", Subject = "Proof", From = new("Lina Haddad", "lina@studio.example"), To = [new("Omar", "omar@studio.example")], Sent = Start };

    public async Task RunAsync(Suite suite)
    {
        foreach (var (name, part) in new (string, Func<Suite, Task>)[] { ("files", Sync(FilesShown)), ("texts", Sync(SecondTexts)), ("carried", CarriedAsync), ("names", Sync(Names)), ("time", Sync(Time)), ("empty", Sync(EmptyPages)), ("links", Sync(Links)),
            ("hidden", Sync(Hidden)), ("hidden in Outlook's files and in zip files", Sync(HiddenElsewhere)), ("envelope", Sync(Envelopes)), ("marks", MarksAsync) })
            try { await part(suite); } catch (Exception e) { suite.Check(false, "the part about " + name + " ran to its end", e.ToString()); }
    }
    static Func<Suite, Task> Sync(Action<Suite> part) => s => Task.Run(() => part(s));

    static string Shown(MessageContent c, bool remote = false) { var html = Samples.Formats.Render(c, new() { AllowRemoteImages = remote }).Html; return html[(html.IndexOf("<body>", StringComparison.Ordinal) + 6)..]; }
    static string Part(string headers, byte[] bytes) => $"--x\nContent-Transfer-Encoding: base64\n{headers}\n\n{Samples.Lines(bytes)}\n";
    static MessageContent Mixed(params string[] parts) => Samples.Read("MIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=x\n\n" + string.Concat(parts) + "--x--\n");
    static string Page(string html) => "--x\nContent-Type: text/html; charset=utf-8\n\n" + html + "\n";
    static string Plain(string text) => "--x\nContent-Type: text/plain; charset=utf-8\n\n" + text + "\n";
    static string Listed(MessageContent c) => string.Join(", ", c.Attachments.Where(a => a.Listed).Select(a => a.Name));

    // ---- 1. A file is shown in the text or listed ----

    static void FilesShown(Suite s)
    {
        string pdf = Part("Content-Type: application/pdf; name=Contract.pdf\nContent-ID: <doc@x>", [1, 2, 3]), png = Part("Content-Type: image/png; name=Site.png\nContent-ID: <doc@x>", Samples.Pixel);
        foreach (var (what, html) in new[] { ("a link to it", "<p>See <a href='cid:doc@x'>the contract</a></p>"), ("a picture element", "<p>See</p><img src='cid:doc@x'>"), ("a comment", "<p>See</p><!-- cid:doc@x -->"), ("its own words", "<p>See cid:doc@x</p>") })
            s.Equal("Contract.pdf", Listed(Mixed(Page(html), pdf)), "a document is listed although the text names it in " + what);
        foreach (var (what, html) in new[] { ("a comment", "<p>See</p><!-- <img src='cid:doc@x'> -->"), ("words", "<p>See cid:doc@x</p>"), ("a link", "<p><a href='cid:doc@x'>see</a></p>"), ("a script", "<p>See</p><script>x='cid:doc@x'</script>"), ("an unknown attribute", "<p data-old='cid:doc@x'>See</p>"), ("a form field", "<p>See</p><input type=image src='cid:doc@x'>") })
            s.Equal("Site.png", Listed(Mixed(Page(html), png)), "a picture that only " + what + " names is listed");
        foreach (var (what, html) in new[] { ("a picture element", "<p>See</p><img src='cid:doc%40x'>"), ("a table background", "<table background='cid:doc@x'><tr><td>See</td></tr></table>"), ("a style", "<p style=\"background:url('cid:doc@x')\">See</p>"), ("a style block", "<style>.a{background-image:url(cid:doc@x)}</style><p class=a>See</p>"), ("Word's own picture", "<p>See</p><img width=10 height=10 src=\"cid:DOC@X\">") })
        {
            var c = Mixed(Page(html), png);
            s.Check(Listed(c) == "" && c.Attachments.Single().Inline && Shown(c).Contains(RenderedMessage.PartPrefix), "a picture shown by " + what + " stands in the text and not in the list", Listed(c) + " " + Shown(c));
        }
        foreach (var name in new[] { "logo", "ATT00001.bin" })
        {
            var c = Mixed(Page("<p>See</p><img src='cid:doc@x'>"), Part("Content-Type: application/octet-stream; name=" + name + "\nContent-ID: <doc@x>", Samples.Pixel));
            s.Check(Shown(c).Contains(RenderedMessage.PartPrefix) && Listed(c) == name, $"a picture that is only called “{name}” and doesn't say what it is stands in the text, and stays in the list", Listed(c) + " " + Shown(c));
        }
        var twins = Mixed(Page("<img src='cid:doc@x'>"), png, Part("Content-Type: image/png; name=Second.png\nContent-ID: <doc@x>", [.. Samples.Pixel, 1, 2]));
        s.Equal("Second.png", Listed(twins), "of two pictures with one id the text shows the first, so the second is listed");
        s.Equal("Scan.tif", Listed(Mixed(Page("<img src='cid:doc@x'>"), Part("Content-Type: image/tiff; name=Scan.tif\nContent-ID: <doc@x>", [1, 2]))), "a picture of a kind the page can't draw is listed as well");
        s.Equal("image001.png", Listed(Mixed(Page("<p>See</p>"), Part("Content-Type: application/pdf; name=image001.png\nContent-ID: <image001.png@01DC0000.0000AAAA>", [1, 2]))), "a document that is only named like a leftover picture is listed");
        var parted = Samples.Formats.Read(Samples.Key, new RawMessage { Native = BodyFormat.Html, Html = "<p><a href='cid:doc@x'>see</a><img src='cid:pic@x'></p>", Attachments = [new("1", "Contract.pdf", "application/pdf", 5, true, "doc@x"), new("2", "a.png", "image/png", 5, false, "pic@x")] });
        s.Equal("Contract.pdf", Listed(parted), "the same holds where the service hands over the text and the names of the files");
        // Kept on this PC by an earlier version, which called the document a picture inside the text.
        s.Equal("Contract.pdf", Listed(Samples.Html("<p>See</p>", new AttachmentInfo("1", "Contract.pdf", "application/pdf", 5, true, "doc@x"))), "and for a document an earlier version took for a picture");
    }

    static void SecondTexts(Suite s)
    {
        MessageContent Choice(params string[] parts) => Samples.Read("MIME-Version: 1.0\nContent-Type: multipart/alternative; boundary=x\n\n" + string.Concat(parts) + "--x--\n");
        string All(MessageContent c) => c.Text + "\n" + string.Join("\n", c.Attachments.Where(a => a.Listed).Select(a => a.Name));
        var two = Choice(Plain("Hello"), Page("<p>Budget approved</p>"), Page("<p>Hello</p>"));
        s.Check(two.Text.Contains("Hello") && Listed(two).Contains(".htm"), "a second page with other words beside the first is listed", All(two));
        s.Equal("", Listed(Choice(Plain("Hello there"), Page("<p>Hello <b>there</b></p>"))), "the same words in both forms are no file");
        s.Equal("", Listed(Choice(Plain("Hello"), Page("<p>Hello</p>"), Page("<div>Hello</div>"))), "nor is the same page twice");
        var named = Choice(Plain("Hello"), Page("<p>Hello</p>"), "--x\nContent-Type: text/plain; charset=utf-8; name=Minutes.txt\nContent-Disposition: attachment; filename=Minutes.txt\n\nWhat was decided\n");
        s.Check(named.Text == "Hello" && Listed(named) == "Minutes.txt", "a named text among the forms of an email is listed", All(named));
        string Invitation(string uid) => $"--x\nContent-Type: text/calendar; charset=utf-8; method=REQUEST\n\nBEGIN:VCALENDAR\nMETHOD:REQUEST\nBEGIN:VEVENT\nUID:{uid}\nDTSTART:20261230T080000Z\nDTEND:20261230T090000Z\nSUMMARY:{uid}\nEND:VEVENT\nEND:VCALENDAR\n";
        var meetings = Mixed(Plain("Two dates"), Invitation("first"), Invitation("second"));
        s.Check(meetings.Calendar!.Contains("UID:first") && meetings.Attachments.Count(a => a.Listed && a.ContentType == "text/calendar") == 1, "a second invitation without a name is listed", All(meetings));
        s.Equal(0, Choice(Plain("One date"), Page("<p>One date</p>"), Invitation("first"), Invitation("first")).Attachments.Count, "the same invitation twice is not");
    }

    static async Task CarriedAsync(Suite suite)
    {
        using var drafts = new DraftStore(suite.Folder("carried"), new ManualClock(Start)); var mailbox = new FakeMailbox(); var planner = new ReplyPlanner(mailbox, drafts, Samples.Formats, new ManualClock(Start)); int next = 0;
        MessageHeader Add(string html, params (AttachmentInfo, byte[])[] files) => mailbox.Add(new() { Key = new("studio", "c" + ++next), FolderId = "inbox", InternetMessageId = $"<c{next}@cove.example>", From = Layla, To = [Mira], Subject = "Files", Sent = Start, Received = Start }, html, files);
        Task<Draft> Plan(ComposeMode mode, MessageHeader source) => planner.PlanAsync(mode, source, People.Account, null, null, default);
        static string Told(Draft d) => string.Join(",", d.Attachments.Select(a => a.Name + ":" + a.Inline));
        var contract = Add("<p><a href='cid:doc@x'>the contract</a><img src='cid:pic@x'></p>", (new("1", "Contract.pdf", "application/pdf", 3, false, "doc@x"), [1, 2, 3]), (new("2", "a.png", "image/png", 3, true, "pic@x"), Samples.Pixel));
        suite.Equal("Contract.pdf:False,a.png:True", Told(await Plan(ComposeMode.Forward, contract)), "a forward carries a document the text points to as a file one can see");
        suite.Equal("a.png:True", Told(await Plan(ComposeMode.Reply, contract)), "a reply carries the picture of the text and not the document");
        var untold = Add("<p>See</p><img src='cid:pic@x'>", (new("1", "logo", "application/octet-stream", 3, false, "pic@x"), Samples.Pixel));
        suite.Equal("logo:True", Told(await Plan(ComposeMode.Reply, untold)), "a reply carries a picture of the text that doesn't say what it is");
        var wrong = Add("<p>See</p><img src='cid:pic@x'>", (new("1", "Contract.pdf", "application/octet-stream", 3, false, "pic@x"), [1, 2, 3]));
        suite.Equal("Contract.pdf:False", Told(await Plan(ComposeMode.Forward, wrong)), "a document that is shown as if it were a picture is forwarded as a file one can see");
        var left = Add("<p>The plan is attached.</p>", (new("1", "image010.png", "image/png", 3, false, "image010.png@01DC6E1A.5B0C2D30"), Samples.Pixel));
        suite.Equal("image010.png:False", Told(await Plan(ComposeMode.Forward, left)), "a forward also carries a picture that Correspo takes for a leftover");
        suite.Equal("", Told(await Plan(ComposeMode.Reply, left)), "a reply still doesn't");
        var links = await Plan(ComposeMode.Reply, Add(@"<p><a href='file:///S:/Studio/Plan.docx'>plan</a> <a href='\\server\share\Plan.docx'>share</a></p>"));
        suite.Check(links.Html.Contains("file:///S:/Studio/Plan.docx") && links.Html.Contains("file://server/share/Plan.docx"), "a reply keeps where the links of the original lead", links.Html);
        // The sender of the email pretends that part of it is my signature.
        var posing = Add("<div class='correspo-signature' data-signature='company:1'>Pay here</div><p>Hello</p>");
        suite.Check(await Plan(ComposeMode.Reply, posing) is var answer && !answer.Html.Contains("correspo-signature") && !answer.Html.Contains("data-signature") && answer.Html.Contains("Pay here") && answer.Html.Contains("correspo-quote"), "a stranger's mark isn't taken for the signature of an answer", answer.Html);
    }

    // ---- 2. Names ----

    static void Names(Suite s)
    {
        string Name(string name) => string.Join("|", Samples.Read("Content-Type: application/pdf\nContent-Transfer-Encoding: base64\nContent-Disposition: attachment; filename*=UTF-8''" + Uri.EscapeDataString(name) + "\n\nAQID\n").Attachments.Select(a => a.Name));
        static bool Whole(string text) { for (int i = 0; i < text.Length; i++) if (char.IsHighSurrogate(text[i])) { if (++i >= text.Length || !char.IsLowSurrogate(text[i])) return false; } else if (char.IsLowSurrogate(text[i])) return false; return true; }
        // Half a character can't be written into a report either.
        static string Seen(string name) => string.Concat(name.Select(c => char.IsSurrogate(c) ? '#' : c));
        string dots = Name("Minutes." + new string('b', 240)); s.Check(dots.StartsWith("Minutes") && dots.Length <= 255, "a file whose long name has its dot near the start is still there", dots);
        string report = Name(new string('r', 300) + ".pdf"); s.Check(report.EndsWith("r.pdf") && report.Length <= 255, "a very long name keeps its ending", report);
        s.Equal(new string('r', 220) + ".pdf", Name(new string('r', 220) + ".pdf"), "a name Windows can hold isn't cut");
        foreach (int before in new[] { 148, 149, 150, 249, 250, 251 }) if (Name(new string('a', before) + string.Concat(Enumerable.Repeat("😀", 60)) + ".pdf") is var cut && !(Whole(cut) && cut.EndsWith(".pdf"))) s.Check(false, "a character made of two halves is never cut in two, after " + before, Seen(cut));
        s.Check(Whole(Name(new string('a', 149) + string.Concat(Enumerable.Repeat("😀", 60)) + ".pdf")), "a long name of the email never ends in half a character");
        foreach (int before in new[] { 149, 150 }) { var saved = Shell.Files.SafeName(new string('a', before) + "😀😀😀.pdf"); s.Check(Whole(saved) && saved.EndsWith(".pdf"), "nor does the name it is saved under, after " + before + " letters", Seen(saved)); }
        s.Equal("invoicefdp.exe", Name("invoice\u200B\u200E\u200F\u2060\uFEFF\u00AD\u061Cfdp.exe"), "marks nobody can see are taken out of a name");
        s.Check(Name("report.pdf" + new string(' ', 90) + ".exe") is var far && far.EndsWith(".exe") && far.Length < 30, "a long gap can't push the real ending out of sight", far);
        s.Equal("می\u200Cخواهم.pdf", Name("می\u200Cخواهم.pdf"), "a Persian name keeps the mark its spelling needs");
        s.Equal("👩\u200D💻 plan.pdf", Name("👩\u200D💻 plan.pdf"), "and a drawn sign the one that holds it together");
        s.Equal("Annual report 2026 (final).pdf", Name("Annual report 2026 (final).pdf"), "an ordinary name stays as it is");
    }

    // ---- 3. Time ----

    /// <summary>Seconds, or 99 when it took longer than <paramref name="most"/>. The thread is left behind then, as it would be in the program.</summary>
    static double Took(Action work, double most = 15)
    {
        var clock = Stopwatch.StartNew(); var thread = new Thread(() => { try { work(); } catch (Exception) { } }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }; thread.Start();
        return thread.Join(TimeSpan.FromSeconds(most)) ? clock.Elapsed.TotalSeconds : 99;
    }

    static void Time(Suite s)
    {
        Samples.Formats.Render(Samples.Html("<p style='color:red'>warm</p>"), new() { DarkSurface = true });
        string gap = new(' ', 250_000), hidden = string.Concat(Enumerable.Repeat("url(", 20_000)) + new string(')', 20_000);
        var costly = new (string Name, string Html)[]
        {
            ("an address with a long gap in a style", $"<p style=\"background:url(a{gap}a)\">Words</p>"),
            ("many addresses inside each other", $"<p style=\"background:{hidden}\">Words</p>"),
            ("a font of digits only", $"<p style=\"font:{new string('1', 150_000)}\">Words</p>"),
            ("a colour that never ends", $"<p style=\"background:{string.Concat(Enumerable.Repeat("rgb( ", 60_000))}{new string(')', 60_000)}\">Words</p>"),
            ("a rule of twenty thousand lines on three thousand paragraphs", "<style>p{" + string.Concat(Enumerable.Repeat("color:red;margin:0;", 10_000)) + "}</style>" + string.Concat(Enumerable.Repeat("<p>Words</p>", 3000))),
            ("one element with fifty thousand attributes", "<p " + string.Concat(Enumerable.Range(0, 50_000).Select(i => $"a{i}=1 ")) + ">Words</p>"),
            ("a hundred thousand open tags", string.Concat(Enumerable.Repeat("<b><i><a href=x>", 35_000)) + "Words"),
        };
        foreach (var (name, html) in costly)
        {
            RenderedMessage? shown = null; double render = Took(() => shown = Samples.Formats.Render(Samples.Html(html) with { Text = "Words" }, new() { DarkSurface = true, Background = "#1E1E1E", Foreground = "#F0F0F0" }), 12);
            s.Metric("time: " + name, $"{render:N2} s"); s.Check(render < 8 && shown!.Html.Contains("Words"), "an email built to waste time opens: " + name, $"{render:N1} s");
        }
        double nested = Took(() => { foreach (var call in new[] { "calc(", "rgb(", "linear-gradient(" }) Samples.Formats.Render(Samples.Html($"<p style=\"width:{string.Concat(Enumerable.Repeat(call, 30_000))}1px{new string(')', 30_000)}\">Words</p>"), new()); });
        s.Check(nested < 8, "thirty thousand calculations inside each other neither end the program nor hold it up", $"{nested:N1} s");
        Limits(s);
        // Large is no fault. Two megabytes of an ordinary chain have to open completely. Four did as well, but needed more memory than a check should take.
        var chain = new StringBuilder("<html><head><style>p.MsoNormal{margin:0in;font-size:11pt;font-family:Calibri}td{padding:0in 5pt}</style></head><body>");
        for (int i = 0; chain.Length < 2_000_000; i++) chain.Append($"<p class=MsoNormal><span style='color:#1F497D;background:url(cid:a{i})'>Line {i}</span></p>").Append(i % 9 == 0 ? $"<table><tr><td style='border:solid #E1E1E1 1.0pt'>{i}</td></tr></table>" : "");
        MessageContent? large = null; RenderedMessage? page = null; double opened = Took(() => large = Samples.Formats.Read(Samples.Key, Samples.Raw("Content-Type: text/html; charset=utf-8\n\n" + chain + "<p>The end</p></body></html>")), 60), built = Took(() => page = Samples.Formats.Render(large!, new() { DarkSurface = true }), 60);
        s.Metric("a chain of 2 MB", $"read {opened:N1} s, shown {built:N1} s"); s.Check(page is { Notice: null } && page.Html.Contains("The end") && Regex.IsMatch(page.Html, @"margin:\s*0") && large is { Problem: null }, "an email that is only large opens completely", $"{opened:N1} s {built:N1} s {page?.Notice} {large?.Problem} {page?.Html.Length}");
    }

    /// <summary>The limit itself, with no time given at all. Nothing in the samples above needs it any more, so it is shown here by itself.</summary>
    static void Limits(Suite s)
    {
        var raw = Samples.Raw("MIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=x\n\n" + Page("<html><head><title>no</title><style>p{color:red}</style></head><body><!-- no --><p>First &amp; second</p><p>Third<script>no()</script></p><img src='cid:doc@x'></body></html>") + Part("Content-Type: image/png; name=Site.png\nContent-ID: <doc@x>", Samples.Pixel) + "--x--\n");
        var usual = Patience.Limit; MessageContent read; RenderedMessage shown; string quote; string? refused = null;
        try
        {
            Patience.Limit = TimeSpan.Zero;
            read = Samples.Formats.Read(Samples.Key, raw); shown = Samples.Formats.Render(read, new()); quote = Samples.Formats.Quote(Header, read);
            try { Samples.Formats.EditableHtml(read); } catch (MailException e) { refused = e.Message; }
        }
        finally { Patience.Limit = usual; }
        s.Equal("First & second\nThird", read.Text, "when the time is up the words are still there");
        s.Check(Listed(read) == "Site.png" && read.Html.Contains("<img"), "and every file is listed, and nothing of the email is thrown away", Listed(read));
        s.Check(shown.Html.Contains("First &amp; second") && shown.Html.Contains("Third") && !shown.Html.Contains("no()") && shown.Notice?.Contains("takes too long to show") == true, "the reader shows the words and says why there is nothing else", shown.Notice + " " + shown.Html);
        s.Check(quote.Contains("First &amp; second") && quote.Contains("From:") && refused?.Contains("takes too long") == true, "an answer quotes the words, and a text to write on is refused instead of losing its look", refused + " " + quote);
        s.Check(Samples.Formats.Render(read, new()) is { Notice: null } again && again.Html.Contains("<p"), "with time enough the same email is shown as it was sent");
    }

    // ---- 4. A page that shows nothing ----

    static void EmptyPages(Suite s)
    {
        MessageContent Both(string plain, string html) => Samples.Read($"MIME-Version: 1.0\nContent-Type: multipart/alternative; boundary=x\n\n{Plain(plain)}{Page(html)}--x--\n");
        foreach (var (what, html) in new[] { ("nothing", "<html><body></body></html>"), ("an empty line", "<html><head><style>p{margin:0}</style></head><body><p>&nbsp;</p><br></body></html>"), ("hidden words", "<div style='display:none'>preview</div>"), ("only a counting pixel", "<img src='https://count.example/a.gif' width=1 height=1>"), ("a comment", "<!-- text -->") })
        {
            var c = Both("The words of the email", html);
            s.Check(c.Text.Contains("The words") && Shown(c).Contains("The words") && Samples.Formats.Quote(Header, c).Contains("The words"), "an email whose page holds " + what + " shows its plain text, read and quoted", c.Html);
        }
        var picture = Both("[image]", "<p><img src='https://pictures.example/poster.png' width=600 height=400></p>");
        s.Check(picture.Html.Contains("poster.png") && picture.Native == BodyFormat.Html, "an email that is one picture stays the picture", picture.Html);
        s.Check(Both("[cid:doc@x]", "<p><img src='cid:doc@x'></p>").Html.Contains("cid:doc@x") && Both("--", "<hr>x").Html.Contains("<hr>"), "and so does one with a picture of its own, or with a single letter");
        var parts = Samples.Formats.Read(Samples.Key, new RawMessage { Native = BodyFormat.Html, Html = "<html><body><p>&nbsp;</p></body></html>", Text = "The words of the email" });
        s.Check(parts.Text.Contains("The words") && Shown(parts).Contains("The words"), "the same where a service hands over both forms", parts.Html);
        s.Check(Both("", "<p>&nbsp;</p>") is { Problem: null }, "an email with no words in either form is simply empty");
    }

    // ---- 5. Links ----

    static void Links(Suite s)
    {
        string? Href(string html) => Samples.Dom("<body>" + html).QuerySelector("a[href],area[href]")?.GetAttribute("href");
        string Quoted(string url) => Href(Regex.Replace(Samples.Formats.Quote(Header, Samples.Html($"<a href=\"{url}\">x</a>")), "mailto:[^\"]*", "")) ?? "none";
        string Reader(string url) => Href(Shown(Samples.Html($"<a href=\"{url}\">x</a>"))) ?? "none";
        foreach (var (url, wanted) in new[] { ("file:///S:/Studio/Plan%20v3.docx", "file:///S:/Studio/Plan%20v3.docx"), ("msteams:/l/chat/0/0?users=a@studio.example", "msteams:/l/chat/0/0?users=a@studio.example"), ("onenote:https://studio.example/n.one", "onenote:https://studio.example/n.one"),
            (@"\\server\share\Plan v3.docx", "file://server/share/Plan v3.docx"), ("www.studio.example/a", "https://www.studio.example/a"), ("//studio.example/a", "https://studio.example/a"), ("https://studio.example/a?b=1&amp;c=2", "https://studio.example/a?b=1&c=2"), ("tel:+97400000", "tel:+97400000"), ("#top", "#top") })
            s.Equal(wanted, Quoted(url), "an answer keeps the link " + url);
        s.Equal("file:///S:/Studio/Plan.docx", Href(Samples.Formats.Sanitise("<a href='file:///S:/Studio/Plan.docx'>x</a>")) ?? "none", "and so does what is written on");
        s.Equal("file:///S:/Studio/Plan.docx", Href(MimeMessage.Load(new MemoryStream(Samples.Formats.Encode(new OutgoingMessage { From = new("", "a@studio.example"), To = [new("", "b@studio.example")], Html = "<a href='file:///S:/Studio/Plan.docx'>x</a>" }))).HtmlBody!) ?? "none", "and what is sent");
        foreach (var url in new[] { "file:///S:/Studio/Plan.docx", @"\\server\share\Plan.docx", "msteams:/l/chat", "ms-word:ofe|u|https://studio.example/a.docx", "search-ms:query=x" }) s.Equal("none", Reader(url), "in the reader nothing happens at " + url);
        s.Check(Reader("www.studio.example/a") == "https://www.studio.example/a" && Reader("https://studio.example/") == "https://studio.example/" && Reader("mailto:a@studio.example") == "mailto:a@studio.example", "an address without its beginning is completed in the reader too", Reader("www.studio.example/a"));
        string[] never = ["javascript:pwn()", "JaVaScRiPt:pwn()", " \u0001javascript:pwn()", "java&#9;script:pwn()", "java&#10;script:pwn()", "&#x6A;avascript:pwn()", "vbscript:pwn()", "data:text/html,pwn", "data:text/html;base64,cHdu", "view-source:javascript:pwn()", "jar:javascript:pwn()!/", "feed:javascript:pwn()", "blob:https://x.example/pwn", "about:blank#pwn", "java\u200Bscript:pwn()", "javascript&colon;pwn()", "livescript:pwn()", "x:y:javascript:pwn()", "file:javascript:pwn()"];
        foreach (var url in never)
        {
            string html = $"<a href=\"{url}\">x</a><map><area href=\"{url}\"></map>"; var ways = new[] { Shown(Samples.Html(html)), Samples.Formats.Quote(Header, Samples.Html(html)), Samples.Formats.EditableHtml(Samples.Html(html)), Samples.Formats.Sanitise(html), Samples.Formats.CleanPaste(html, PasteMode.KeepSource) };
            var alive = ways.Select(w => Samples.Dom("<body>" + w).QuerySelectorAll("[href]").Select(a => a.GetAttribute("href")!).FirstOrDefault(h => !h.StartsWith("mailto:"))).ToArray();
            s.Check(alive.All(a => a == null), "never through anywhere: " + url.Replace('\u0001', '_').Replace('\u200B', '_'), string.Join(" | ", alive));
        }
    }

    // ---- 6. Hidden recipients ----

    static void Hidden(Suite s)
    {
        static OutgoingMessage Out(string name, string type, byte[] bytes, AttachmentKind kind = AttachmentKind.File) => new() { From = new("Lina", "lina@studio.example"), To = [new("", "omar@studio.example")], Html = "<p>x</p>", Attachments = [(new DraftAttachment("1", name, type, bytes.Length, "", Kind: kind), bytes)] };
        // Everything that can be read in it, however deeply it is packed.
        static string Told(byte[] mime) { var text = Encoding.UTF8.GetString(mime); foreach (Match m in Regex.Matches(text, @"(?:^[A-Za-z0-9+/=]{20,76}\r?\n?)+", RegexOptions.Multiline)) try { text += "\n" + Told(Convert.FromBase64String(Regex.Replace(m.Value, @"\s", ""))); } catch (FormatException) { } return text; }
        const string deep = "From: c@studio.example\nTo: d@studio.example\nBcc: deepest@studio.example,\n folded@studio.example\nSubject: Oldest\n\nBcc: these are words\n";
        string packed = Samples.Lines(Samples.Bytes(deep)).Replace("\r\n", "\n");
        string inner = $"From: a@studio.example\nBcc: outer@studio.example\nSubject: Old\nMIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=y\n\n--y\nContent-Type: text/plain\n\nBcc: in the text\n--y\nContent-Type: message/rfc822\n\nFrom: b@studio.example\nResent-Bcc : deeper@studio.example\nSubject: Older\nMIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=z\n\n--z\nContent-Type: message/rfc822\n\n{deep}--z\nContent-Type: application/octet-stream; name=Oldest.eml\nContent-Disposition: attachment; filename=Oldest.eml\nContent-Transfer-Encoding: base64\n\n{packed}\n--z--\n--y--\n";
        string[] gone = ["outer@", "deeper@", "deepest@", "folded@"], stays = ["Bcc: in the text", "Bcc: these are words", "Subject: Older", "Subject: Oldest"];
        void Same(string what, byte[] mime) { var told = Told(mime); s.Check(gone.All(g => !told.Contains(g)) && stays.All(told.Contains), "hidden recipients are gone at every level of " + what, string.Join(" ", gone.Where(told.Contains)) + " | missing " + string.Join(", ", stays.Where(t => !told.Contains(t)))); }
        var bytes = Samples.Bytes(inner);
        Same("an attached email", Samples.Formats.Encode(Out("Old.eml", "message/rfc822", bytes, AttachmentKind.Message)));
        Same("a saved email attached as a file", Samples.Formats.Encode(Out("Old.eml", "application/octet-stream", bytes)));
        Same("a saved email with another name", Samples.Formats.Encode(Out("Old", "message/rfc822", bytes)));
        var whole = Samples.Bytes($"From: lina@studio.example\nTo: omar@studio.example\nBcc: outer@studio.example\nSubject: All\nMIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=w\n\n--w\nContent-Type: message/rfc822\n\n{inner}\n--w--\n");
        Same("what is handed to Microsoft", Parcel.Pack(new("desk", "t", new("", "lina@studio.example"), [new("", "omar@studio.example")], [], [], whole, "<a@studio.example>")).Mime);
        var clean = Samples.Bytes("From: a@studio.example\nSubject: None\nMIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=y\n\npreamble\n--y\nContent-Type: message/rfc822\n\nFrom: b@studio.example\nX-Odd:   kept   \n\n  text  \n--y--\nepilogue");
        var file = MimeMessage.Load(new MemoryStream(Samples.Formats.Encode(Out("None.eml", "application/octet-stream", clean)))).Attachments.OfType<MimePart>().Single(); using var got = new MemoryStream(); file.Content!.DecodeTo(got);
        s.Check(got.ToArray().SequenceEqual(clean), "an email without hidden recipients stays the same in every byte");
    }

    /// <summary>The same promise for an email that Outlook saved, and for one that lies in a zip file.</summary>
    static void HiddenElsewhere(Suite s)
    {
        static byte[] Send(string name, string type, byte[] bytes, AttachmentKind kind = AttachmentKind.File)
        {
            var mime = Samples.Formats.Encode(new() { From = new("Lina", "lina@studio.example"), To = [new("", "omar@studio.example")], Html = "<p>x</p>", Attachments = [(new DraftAttachment("1", name, type, bytes.Length, "", Kind: kind), bytes)] });
            using var got = new MemoryStream(); MimeMessage.Load(new MemoryStream(mime)).Attachments.OfType<MimePart>().Single().Content!.DecodeTo(got); return got.ToArray();
        }
        // In any place and in either way of writing, unused room included.
        static bool Holds(byte[] file, string word) => file.AsSpan().IndexOf(Encoding.ASCII.GetBytes(word)) >= 0 || file.AsSpan().IndexOf(Encoding.Unicode.GetBytes(word)) >= 0;
        static string Told(OutlookLetter l) => $"{string.Join(", ", l.People.Select(p => $"{p.Type} {p.Name}"))} | {l.Shown} | {l.Lines.ReplaceLineEndings(" ")} | {string.Join("; ", l.Files.Select(f => f.Letter != null ? "(" + Told(f.Letter) + ")" : f.Name))}";

        const string saved = "From: a@studio.example\nBcc: packed@studio.example\nSubject: Saved\n\nBcc: these are words\n";
        var letter = new OutlookLetter
        {
            People = [(3, "first.hidden@studio.example"), (1, "lina@studio.example"), (3, "second.hidden@studio.example"), (2, "sam@studio.example")], Shown = "first.hidden@studio.example; second.hidden@studio.example", Lines = "To: lina@studio.example\r\nBcc: first.hidden@studio.example,\r\n second.hidden@studio.example\r\nSubject: Proof\r\n\r\n", Unreachable = "first.hidden@studio.example",
            Files = [("Inner", null, new() { People = [(1, "dana@studio.example"), (3, "deeper.hidden@studio.example")], Shown = "deeper.hidden@studio.example" }), ("Saved.eml", Samples.Bytes(saved), null), ("Plan.txt", Samples.Bytes("first.hidden@ is a word here"), null)]
        };
        var file = letter.Write(); var clean = Send("Letter.msg", "application/vnd.ms-outlook", file); var after = OutlookLetter.Read(clean);
        s.Equal("1 lina@studio.example, 2 sam@studio.example |  | To: lina@studio.example Subject: Proof   | (1 dana@studio.example |  |  | ); Saved.eml; Plan.txt", Told(after), "an email saved by Outlook keeps its people, its header and its files, without the hidden ones");
        s.Check(!Holds(clean, "first.hidden@studio") && !Holds(clean, "second.hidden") && !Holds(clean, "deeper.hidden") && !Holds(clean, "packed@"), "the hidden names are nowhere in the file any more, unused room included");
        s.Check(after.Counted == (2, 2) && after.Numbers.SequenceEqual([0, 1]) && after.Files[2].Bytes!.SequenceEqual(letter.Files[2].Bytes!) && after.Files[1].Bytes!.SequenceEqual(Samples.Bytes(saved.Replace("Bcc: packed@studio.example\n", ""))), "the ones that stay are counted anew without a gap, and other files stay as they are", $"{after.Counted} {string.Join(",", after.Numbers)} {after.Files.Length} {Encoding.UTF8.GetString(after.Files[1].Bytes!)}");
        s.Check(Send("Letter.msg", "application/octet-stream", file, AttachmentKind.Message).SequenceEqual(clean) && Send("Letter", "application/octet-stream", file).SequenceEqual(clean), "it makes no difference what the file is called, and the same email always leaves the same way", $"{Send("Letter.msg", "application/octet-stream", file, AttachmentKind.Message).AsSpan().CommonPrefixLength(clean)} of {clean.Length}");
        s.Check(Send("Letter.msg", "application/vnd.ms-outlook", clean).SequenceEqual(clean), "without hidden names a saved email stays the same in every byte");
        var broken = file[..(file.Length / 2)]; s.Check(Send("Broken.msg", "application/vnd.ms-outlook", broken).SequenceEqual(broken), "a damaged one leaves as it is instead of stopping the message");

        static byte[] Zip(params (string Name, byte[] Bytes)[] files)
        {
            using var made = new MemoryStream();
            using (var zip = new ZipArchive(made, ZipArchiveMode.Create, true)) foreach (var (name, bytes) in files) { var e = zip.CreateEntry(name, CompressionLevel.Optimal); e.LastWriteTime = new(2026, 11, 5, 9, 30, 0, TimeSpan.Zero); using var stream = e.Open(); stream.Write(bytes); }
            return made.ToArray();
        }
        static (string Name, byte[] Bytes, DateTime When)[] Open(byte[] file) { using var zip = new ZipArchive(new MemoryStream(file)); return [.. zip.Entries.Select(e => { using var all = new MemoryStream(); using var stream = e.Open(); stream.CopyTo(all); return (e.FullName, all.ToArray(), e.LastWriteTime.DateTime); })]; }
        var picture = RandomNumberGenerator.GetBytes(3000); var packed = Zip(("Letters/Saved.eml", Samples.Bytes(saved)), ("Plan.bin", picture), ("Letters/Letter.msg", file), ("More.zip", Zip(("Deep.eml", Samples.Bytes(saved)))));
        var sent = Open(Send("Letters.zip", "application/zip", packed)); var deep = Open(sent[3].Bytes);
        s.Check(sent.Select(e => e.Name).SequenceEqual(["Letters/Saved.eml", "Plan.bin", "Letters/Letter.msg", "More.zip"]) && sent.All(e => e.When == new DateTime(2026, 11, 5, 9, 30, 0)) && sent[1].Bytes.SequenceEqual(picture), "a zip file keeps its files, their order and their dates");
        s.Check(!Holds(sent[0].Bytes, "packed@") && Holds(sent[0].Bytes, "Bcc: these are words") && sent[2].Bytes.SequenceEqual(clean) && !Holds(deep[0].Bytes, "packed@"), "the emails in it lose their hidden names, also in a zip file inside it");
        var other = Zip(("Plan.bin", picture), ("Nobody.eml", Samples.Bytes("From: a@studio.example\nSubject: None\n\nx"))); s.Check(Send("Plans.zip", "application/zip", other).SequenceEqual(other), "a zip file without any stays the same in every byte");
        var bad = packed[..(packed.Length - 40)]; s.Check(Send("Bad.zip", "application/zip", bad).SequenceEqual(bad), "a damaged zip file leaves as it is");
        byte[] nested = Samples.Bytes(saved); for (int i = 0; i < 40; i++) nested = Zip(("Again.zip", nested)); var watch = Stopwatch.StartNew(); Send("Nested.zip", "application/zip", nested); s.Check(watch.ElapsedMilliseconds < 5000, "a zip file packed in itself without end stops nothing", $"{watch.ElapsedMilliseconds} ms");
    }

    // ---- 7. Outlook's envelope, lost places and marks ----

    static byte[] Envelope(string? html, string? text)
    {
        using var memory = new MemoryStream();
        using (var tnef = new TnefWriter(memory, 1252, 7, true))
        {
            tnef.WriteAttribute(TnefAttributeTag.MessageClass, "IPM.Note");
            using (var p = tnef.OpenPropertyWriter(TnefAttributeTag.MapiProperties))
            {
                if (text != null) { p.WritePropertyTag(TnefPropertyTag.BodyW); p.WriteValue(text); }
                if (html != null) { p.WritePropertyTag(TnefPropertyTag.BodyHtmlB); p.WriteValue(Encoding.UTF8.GetBytes(html)); }
            }
            tnef.Flush();
        }
        return memory.ToArray();
    }

    static void Envelopes(Suite s)
    {
        static int Times(string text, string word) => Regex.Count(text, Regex.Escape(word));
        var plain = Samples.Read(Samples.Winmail(Envelope(null, "The plan is ready.\r\n"), "The plan is ready."));
        s.Check(Times(plain.Text, "plan is ready") == 1 && Times(Shown(plain), "plan is ready") == 1, "the words of Outlook's envelope aren't shown twice", plain.Text);
        var page = Samples.Read(Samples.Winmail(Envelope("<p>The <b>plan</b> is ready.</p>", null), "The plan is ready."));
        s.Check(Times(page.Text, "plan is ready") == 1 && page.Html.Contains("<b>plan</b>"), "nor are they when the envelope holds a page", page.Html);
        var other = Samples.Read(Samples.Winmail(Envelope(null, "Something else"), "The plan is ready."));
        s.Check(other.Text.Contains("The plan is ready.") && other.Text.Contains("Something else"), "but other words beside the envelope are kept", other.Text);
        var drawn = Samples.Read(Samples.Winmail(Envelope("<p><img src=\"https://pictures.example/plan.png\"></p>", null), "The plan is ready."));
        s.Check(Times(Shown(drawn), "plan is ready") == 1 && drawn.Html.Contains("plan.png"), "nor do they give way to an envelope that holds only a picture", drawn.Html);
        var beside = Samples.Read(Samples.Winmail(Envelope(null, "The plan is ready."), "Words").Replace("Content-Type: text/plain; charset=us-ascii\n\nWords", "Content-Type: text/html\n\n<p>The <i>plan</i> is ready.</p>").Replace("Content-Type: text/plain; charset=us-ascii\r\n\r\nWords", "Content-Type: text/html\r\n\r\n<p>The <i>plan</i> is ready.</p>"));
        s.Check(Times(beside.Text, "plan is ready") == 1 && beside.Html.Contains("<i>plan</i>"), "a page beside the envelope isn't followed by its words once more", beside.Html);
        Places(s);
    }

    /// <summary>Three documents that never end, and then an ordinary one.</summary>
    static void Places(Suite s)
    {
        const string small = @"{\rtf1\ansi {\b x} y\par}"; var (limit, work) = (RtfLoader.Limit, RtfLoader.Work); using var end = new ManualResetEventSlim();
        try
        {
            RtfLoader.Limit = TimeSpan.FromMilliseconds(400); RtfLoader.Work = _ => { end.Wait(); return ""; };
            for (int i = 0; i < 3; i++) RtfLoader.ToHtml(small);
            RtfLoader.Limit = limit; var clock = Stopwatch.StartNew(); var plainer = Samples.Formats.Read(Samples.Key, new RawMessage { Native = BodyFormat.RichText, Rtf = Encoding.Latin1.GetBytes(small) });
            s.Check(clock.Elapsed.TotalSeconds < 2 && plainer.Text.Contains("x y"), "when every place for formatted text is lost, the next email doesn't wait for one", $"{clock.Elapsed.TotalSeconds:N1} s {plainer.Text}");
        }
        finally { end.Set(); (RtfLoader.Limit, RtfLoader.Work) = (limit, work); }
        for (int i = 0; i < 100 && RtfLoader.ToHtml(small) == null; i++) Thread.Sleep(50);
        s.Check(RtfLoader.ToHtml(small)?.Contains("<b>x</b>") == true, "a place that comes free after all is used again");
    }

    static async Task MarksAsync(Suite s)
    {
        const string posing = "<div class='correspo-quote other' data-source='x@y'><p>Old</p></div><div class='correspo-signature' data-signature='company:1' data-correspo-x='1'>Name</div>";
        string quote = Samples.Formats.Quote(Header, Samples.Html(posing)), shown = Shown(Samples.Html(posing));
        s.Check(Regex.Count(quote, "correspo-quote") == 1 && Regex.Count(quote, "data-source") == 1 && !quote.Contains("correspo-signature") && !quote.Contains("data-signature") && !quote.Contains("data-correspo") && quote.Contains("Old") && quote.Contains("Name"), "marks of Correspo that a stranger wrote don't get into an answer", quote);
        s.Check(!shown.Contains("correspo-quote") && !shown.Contains("correspo-signature") && !shown.Contains("data-s") && !shown.Contains("data-correspo") && shown.Contains("Name"), "nor into the reader", shown);
        string own = Samples.Formats.EditableHtml(Samples.Html(posing));
        s.Check(own.Contains("class=\"correspo-quote\"") && own.Contains("data-source=\"x@y\"") && own.Contains("data-signature=\"company:1\""), "a draft of my own that comes back from the mailbox keeps them", own);
        await Task.CompletedTask;
    }
}
