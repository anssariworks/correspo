using System.Text.Json.Nodes;
using System.Windows.Controls;
using Correspo.Controlled;
using Correspo.Outgoing;
using Correspo.Shell;
using MimeKit;

namespace Correspo.Verify;

/// <summary>A signature a company hands out: filled in from its directory, in the message once and word for word, and never with a person's name on a shared address.</summary>
sealed class CompanySignatureChecks : IChecks
{
    public string Area => "Company signatures";
    public int Minimum => 40;
    public int Order => 62;
    const string Logo = "https://pictures.northline.example/signature-";

    /// <summary>The practice directory, which can fall silent.</summary>
    class Quiet : System.Reflection.DispatchProxy
    {
        object inner = null!; public static bool Silent; public static int Asked;
        public static IMailProvider Around(IMailProvider provider) { Silent = false; Asked = 0; var p = Create<IWhole, Quiet>(); ((Quiet)(object)p).inner = provider; return p; }
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IDirectory.FindPeopleAsync)) { Asked++; if (Silent) return Task.FromException<IReadOnlyList<Person>>(new MailException(MailError.Offline, "The directory can't be reached.")); }
            return method.Invoke(inner, args);
        }
    }
    static string Sample { get { var at = new DirectoryInfo(AppContext.BaseDirectory); while (at != null && !File.Exists(Path.Combine(at.FullName, "docs", "company-signature-sample.json"))) at = at.Parent; return Path.Combine(at?.FullName ?? throw new FileNotFoundException("The sample signature is missing."), "docs", "company-signature-sample.json"); } }

    public async Task RunAsync(Suite suite)
    {
        string text = File.ReadAllText(Sample); Reading(suite, text); Encoding(suite, CompanySignature.Read(text)); await WritingAsync(suite);
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    static void Reading(Suite suite, string text)
    {
        var made = CompanySignature.Read(text); string layout = string.Concat(JsonNode.Parse(text)!["html"]!.AsArray().Select(l => (string)l!));
        string Plainly(string name, string title, string mobile, string email, int height)
        {
            // The same by hand, one step after the other, as the company's own program does it.
            string s = layout; string Cut(string all, string mark) { int a = all.IndexOf($"<!--{mark}-->"), b = all.IndexOf($"<!--/{mark}-->"); return all[..a] + all[(b + mark.Length + 8)..]; }
            if (title == "") s = Cut(s, "T"); if (mobile == "") s = Cut(s, "M");
            foreach (var mark in new[] { "<!--T-->", "<!--/T-->", "<!--M-->", "<!--/M-->" }) s = s.Replace(mark, "");
            return s.Replace("{{HEIGHT}}", height.ToString()).Replace("{{NAME_PADDING}}", title == "" ? "padding:0 0 6px 0;" : "").Replace("{{NAME}}", name).Replace("{{TITLE}}", title).Replace("{{MOBILE_LINK}}", mobile.Replace(" ", "")).Replace("{{MOBILE}}", mobile).Replace("{{EMAIL}}", email);
        }
        var whole = made.Fill(new("Sara Example", "Senior Consultant", "+971 50 000 0000", "sara@northline.example"));
        suite.Equal(Plainly("Sara Example", "Senior Consultant", "+971 50 000 0000", "sara@northline.example", 84), whole.Html, "a whole signature is the company's layout to the letter");
        suite.Equal("Sara Example\nSenior Consultant\n+971 50 000 0000\nsara@northline.example\nNorthline Studio", whole.Text, "and has its plain text");
        var bare = made.Fill(new("Sara Example", "Senior Consultant", "  ", "sara@northline.example"));
        suite.Equal(Plainly("Sara Example", "Senior Consultant", "", "sara@northline.example", 64), bare.Html, "without a mobile number its row goes and the picture is shorter by as much");
        suite.Equal("Sara Example\nSenior Consultant\nsara@northline.example\nNorthline Studio", bare.Text, "in plain text too");
        suite.Equal(Plainly("Sara Example", "", "", "sara@northline.example", 40), made.Fill(new("Sara Example", "", "", "sara@northline.example")).Html, "without a title as well");
        string odd = made.Fill(new("O'Neil & \"Sons\" <b>", "{{EMAIL}} $1", "", "o@northline.example")).Html;
        suite.Check(odd.Contains("O&#39;Neil &amp; &quot;Sons&quot; &lt;b&gt;", StringComparison.Ordinal) && odd.Contains("{{EMAIL}} $1", StringComparison.Ordinal), "a name or a title is only text, whatever it looks like", odd);

        suite.Check(made.Shows(Logo + "64.png") && made.Shows(Logo + "84.png") && !made.Shows("https://pictures.northline.example/other.png") && !made.Shows("https://elsewhere.example/signature-84.png"), "it knows its own picture at every height and no other address");

        PersonDetails sam = new("Sam Haddad", "Designer", "", "sam.haddad@northline.example");
        suite.Check(made.For(new("", "SAM.Haddad@Northline.example"), sam)?.Html.Contains("Sam Haddad", StringComparison.Ordinal) == true, "one's own address signs with one's own details, whatever its capitals");
        suite.Check(made.For(new("Sam Haddad", "REPORTS@northline.example"), sam) is { } shared && shared.Html.Contains("Reporting desk", StringComparison.Ordinal) && !shared.Html.Contains("Haddad", StringComparison.Ordinal) && !shared.Html.Contains("Designer", StringComparison.Ordinal), "a shared address signs with its own name and nobody's");
        suite.Check(made.For(new("", "dana@northline.example"), sam) == null && made.For(new("", "sam@haddad.example"), sam) == null, "any other address has no signature");
        suite.Check(made.For(new("", sam.Address), null) == null, "and without the directory nothing is invented");

        void Refused(string why, Action<JsonObject> spoil) { var copy = JsonNode.Parse(text)!.AsObject(); spoil(copy); string? said = null; try { CompanySignature.Read(copy.ToJsonString()); } catch (MailException ex) { said = ex.Message; } suite.Check(said?.StartsWith("This company signature can't be used.", StringComparison.Ordinal) == true, why, said); }
        void Layout(string why, string html) => Refused(why, o => o["html"] = html + layout);
        Layout("a program in the layout is refused", "<script>alert(1)</script>"); Layout("an event in the layout is refused", "<img src=\"https://a.example/a.png\" onerror=\"x()\">"); Layout("a form is refused", "<form action=\"https://a.example\"></form>");
        Layout("a picture without encryption is refused", "<img src=\"http://a.example/a.png\">"); Layout("a file of this PC is refused", "<img src=file:///c:/a.png>"); Layout("a disguised program link is refused", "<a href=\"java&#115;cript:x()\">x</a>");
        Layout("a place nobody explains is refused", "{{SALARY}}"); Refused("a missing part is refused", o => o["optional"]!["X"] = "TITLE"); Refused("a later kind of file is refused", o => o["correspoSignature"] = 2);
        Refused("a file name for an id is refused", o => o["id"] = "..\\up"); Refused("an address without a name is refused", o => o["addresses"]![0]!["name"] = ""); Refused("a file without plain text is refused", o => o["text"] = new JsonArray());
        string? broken = null; try { CompanySignature.Read(text[..200]); } catch (MailException ex) { broken = ex.Message; } suite.Check(broken?.Contains("line", StringComparison.Ordinal) == true, "half a file says where it ends", broken);
    }

    static void Encoding(Suite suite, CompanySignature made)
    {
        var formats = Samples.Formats; var sealed1 = made.Fill(new("Sara Example", "Senior Consultant", "+971 50 000 0000", "sara@northline.example"));
        string Block(string id, string inside) => $"<div class=\"correspo-signature\" data-signature=\"{id}\">{inside}</div>";
        string quote = formats.Quote(new MessageHeader { Key = new("a", "q"), FolderId = "f", From = new("Mats", "mats@solaria.example"), To = [], Subject = "Before", Sent = DateTimeOffset.UnixEpoch, Received = DateTimeOffset.UnixEpoch, InternetMessageId = "q@solaria.example", Cc = [] },
            new MessageContent { Key = new("a", "q"), Native = BodyFormat.Html, Html = $"<p>Earlier words</p>{Block("company:northline-studio", "<p>Somebody else's signature</p>")}", Text = "Earlier words" });
        MimeMessage Sent(string html, SealedSignature? signature, BodyFormat format = BodyFormat.Html) => MimeMessage.Load(new MemoryStream(formats.Encode(new OutgoingMessage { From = new("Sara", "sara@northline.example"), To = [new("", "dana@tidewater.example")], Subject = "S", Html = html, InternetMessageId = "x@northline.example", Date = DateTimeOffset.UnixEpoch, Signature = signature, Format = format })));
        var mail = Sent("<p>New words</p>" + Block(made.Id, formats.Sanitise(sealed1.Html)) + quote, sealed1); string html = mail.HtmlBody!.Replace("\r\n", "\n"), plain = mail.TextBody!.Replace("\r\n", "\n");
        suite.Check(html.Contains(sealed1.Html, StringComparison.Ordinal), "the signature leaves exactly as the company wrote it", html);
        suite.Check(html.IndexOf("New words", StringComparison.Ordinal) < html.IndexOf(Logo, StringComparison.Ordinal) && html.IndexOf(Logo, StringComparison.Ordinal) < html.IndexOf("Earlier words", StringComparison.Ordinal) && html.Split(Logo).Length == 2, "once, below the new words and above the quoted message");
        suite.Check(html.Contains("Somebody else's signature", StringComparison.Ordinal), "the signature in the quoted message stays as it came");
        suite.Check(plain.Contains(sealed1.Text, StringComparison.Ordinal) && !plain.Contains("correspo", StringComparison.OrdinalIgnoreCase) && !html.Contains("data-signature", StringComparison.Ordinal), "the plain text carries its plain form, and no mark is left", plain);
        suite.Equal(0, mail.BodyParts.OfType<MimePart>().Count(p => p.ContentType.IsMimeType("image", "*")), "its picture stays a link and is never attached");
        suite.Check(Sent("<p>New words</p>" + Block(made.Id, "<p>x</p>"), sealed1, BodyFormat.PlainText) is { HtmlBody: null } only && only.TextBody!.Replace("\r\n", "\n").Contains(sealed1.Text, StringComparison.Ordinal), "a message in plain text has it as well");
        suite.Check(!Sent("<p>New words</p>" + quote, sealed1).HtmlBody!.Contains(Logo, StringComparison.Ordinal), "taken out of the text, it doesn't come back in the quoted message");
    }

    static async Task WritingAsync(Suite suite)
    {
        string profile; Guid kept; int Count(string html) => html.Split("data-signature=\"company:").Length - 1;
        await using (var w = await World.OpenAsync(suite, "company", prefs: p => p.Theme = "Light", wrap: Quiet.Around))
        {
            profile = w.Profile; var main = w.Main; var desk = w.Desk; await w.IndexedAsync(); await desk.SettleSignaturesAsync(desk.Work);
            async Task<ComposeView> Start(ComposeMode mode = ComposeMode.New, MessageRow? source = null) { var old = main.Compose; await desk.ComposeAsync(main, mode, source, Mail.Sam); return await main.ComposedAsync(old); }
            async Task From(ComposeView c, string address) { World.Click(c.FromMenu().OfType<MenuItem>().First(i => ((string)i.Header).Contains($"<{address}>", StringComparison.Ordinal))); await World.SettleAsync(700); }

            // Taken in on the Preferences page, where it can be seen and not written into.
            Preferences.Open(main, "Signatures"); var p = Preferences.Current(desk)!; var s = p.Signatures!; await s.Ready; await World.SettleAsync();
            SignaturePage.Picked = () => Sample; try { await s.ImportAsync(); } finally { SignaturePage.Picked = null; } await s.Ready; await World.UntilAsync(() => s.Editor.Ready, "the company signature"); await World.SettleAsync(400);
            suite.Check(p.MessageText.Contains("Added “Northline Studio”", StringComparison.Ordinal) && p.MessageText.Contains(Mail.Sam, StringComparison.Ordinal), "importing the file says whose messages start with it", p.MessageText);
            string shown = await s.Editor.EvalAsync("document.querySelector('#editor, [contenteditable]').isContentEditable + ' ' + document.body.innerText");
            suite.Check(shown.StartsWith("false", StringComparison.Ordinal) && shown.Contains("Haddad", StringComparison.Ordinal) && !World.ById<TextBox>(p, "Signatures.Name").IsReadOnly == false, "the page shows mine and lets nobody write into it", shown);
            suite.Check(s.AboutText.Contains("company directory", StringComparison.Ordinal) && !Writing.Words(s).Contains("Reporting desk", StringComparison.Ordinal), "and says where the details come from, with nothing about other addresses", s.AboutText);
            suite.Equal("true 240", await s.Editor.EvalAsync("document.querySelector('img[src]').complete + ' ' + document.querySelector('img[src]').naturalWidth"), "the logo is in the preview");
            await World.ShotAsync(p, Path.Combine(suite.Evidence, "signatures-company-light.png")); await p.SaveAsync(); await World.SettleAsync(300);

            // A new message, a reply and a forward.
            var c = await Start(); string html = await c.Editor.HtmlAsync(); suite.Check(Count(html) == 1 && html.Contains("Haddad", StringComparison.Ordinal), "a new message has it once", html);
            suite.Equal("false", await c.Editor.EvalAsync("String(document.querySelector('[data-signature]').isContentEditable)"), "and it can't be typed into");
            c.To.Add([new("Dana", Mail.Dana)]); c.SubjectBox.Text = "Company new"; await c.Editor.TypeAsync("Words above."); await World.ShotAsync(main, Path.Combine(suite.Evidence, "company-signature-compose-light.png"));
            World.Click(c.SendButton); await World.UntilAsync(() => w.Received(Mail.Dana, "Company new").Count == 1, "the new message", 20); var got = w.Received(Mail.Dana, "Company new")[0].Mime.HtmlBody!;
            suite.Check(got.Split(Logo).Length == 2 && got.IndexOf("Words above.", StringComparison.Ordinal) is > 0 and var at && at < got.IndexOf(Logo, StringComparison.Ordinal), "it arrives once, below what was written", got);
            var letter = w.Service.Inspect(Mail.Sam).First(i => i.Folder.Kind == FolderKind.Inbox && !MimeMessage.Load(new MemoryStream(i.Mime)).Attachments.Any()); var row = await w.RowAsync(letter.Key);
            foreach (var mode in new[] { ComposeMode.Reply, ComposeMode.Forward })
            {
                c = await Start(mode, row); html = await c.Editor.HtmlAsync(); int mine = html.IndexOf("data-signature=\"company:", StringComparison.Ordinal), quoted = html.IndexOf("data-source", StringComparison.Ordinal);
                suite.Check(Count(html) == 1 && mine > 0 && mine < quoted, $"a {mode.ToString().ToLowerInvariant()} has it once, above the quoted message", $"{Count(html)} at {mine}, quote at {quoted}");
                if (mode == ComposeMode.Forward) { c.To.Set([new("Dana", Mail.Dana)], ""); c.SubjectBox.Text = "Company forward"; await c.Editor.TypeAsync("See below."); World.Click(c.SendButton); await World.UntilAsync(() => w.Received(Mail.Dana, "Company forward").Count == 1, "the forward", 20); suite.Equal(2, w.Received(Mail.Dana, "Company forward")[0].Mime.HtmlBody!.Split(Logo).Length, "and arrives with it once"); }
                else await desk.DiscardAsync(c.Id);
                await World.SettleAsync(200);
            }

            // Another address.
            c = await Start(); c.To.Add([new("Dana", Mail.Dana)]); c.SubjectBox.Text = "Company shared"; await c.Editor.TypeAsync("From the desk."); await From(c, Mail.Reports); html = await c.Editor.HtmlAsync();
            suite.Check(Count(html) == 1 && html.Contains("Reporting desk", StringComparison.Ordinal) && !html.Contains("Haddad", StringComparison.Ordinal), "changing From fills it in anew for the shared address", html);
            suite.Check(c.FromLabel.Contains("Reporting desk", StringComparison.Ordinal), "and From shows the name the address goes by", c.FromLabel);
            World.Click(c.SendButton); await World.UntilAsync(() => w.Received(Mail.Dana, "Company shared").Count == 1, "the shared message", 20); var mime = w.Received(Mail.Dana, "Company shared")[0].Mime;
            suite.Check(mime.From.Mailboxes.Single() is { Name: "Reporting desk", Address: Mail.Reports } && !(mime.HtmlBody + mime.TextBody + mime.From).Contains("Haddad", StringComparison.OrdinalIgnoreCase), "no person's name is in the message, in the signature, the text or the From line", mime.From + "\n" + mime.TextBody);
            c = await Start(); await c.Editor.TypeAsync("Elsewhere."); await From(c, Mail.Freelance); html = await c.Editor.HtmlAsync(); suite.Check(Count(html) == 0 && !html.Contains(Logo, StringComparison.Ordinal), "an address outside the company loses it", html);
            await From(c, Mail.Sam); html = await c.Editor.HtmlAsync(); suite.Check(Count(html) == 1 && html.Contains("Elsewhere.", StringComparison.Ordinal), "and gets it back on the way back, with the text untouched", html);
            c.SubjectBox.Text = "Company draft"; await c.SaveAsync(); kept = c.Id;
            int asked = Quiet.Asked; await desk.DiscardAsync((await Start()).Id); suite.Equal(asked, Quiet.Asked, "the directory is asked once a day, not once a message");
        }
        await using (var w = await World.OpenAsync(suite, "company", profile, wrap: Quiet.Around))
        {
            var main = w.Main; Quiet.Silent = true; await w.Desk.OpenDraftAsync(kept); await World.UntilAsync(() => main.Compose is { Ready: true }, "the draft again"); var c = main.Compose!; await World.SettleAsync(500); string html = await c.Editor.HtmlAsync();
            suite.Check(Count(html) == 1 && html.Contains("Elsewhere.", StringComparison.Ordinal), "a draft opened again after a restart has one, not two", html);
            c.To.Add([new("Dana", Mail.Dana)]); World.Click(c.SendButton); await World.UntilAsync(() => w.Received(Mail.Dana, "Company draft").Count == 1, "the draft to arrive", 20); suite.Equal(2, w.Received(Mail.Dana, "Company draft")[0].Mime.HtmlBody!.Split(Logo).Length, "and is sent with it once, exactly");
            w.Clock.Advance(TimeSpan.FromDays(2)); int asked = Quiet.Asked; var old = main.Compose; await w.Desk.ComposeAsync(main, ComposeMode.New, null, Mail.Sam); c = await main.ComposedAsync(old); html = await c.Editor.HtmlAsync();
            suite.Check(Quiet.Asked > asked && html.Contains("Haddad", StringComparison.Ordinal), "with the directory out of reach after a day, the last details are used"); await w.Desk.DiscardAsync(c.Id);
            File.Delete(Path.Combine(w.Desk.Work.Root, "company-details.json")); old = main.Compose; await w.Desk.ComposeAsync(main, ComposeMode.New, null, Mail.Sam); c = await main.ComposedAsync(old); html = await c.Editor.HtmlAsync();
            suite.Check(Count(html) == 0 && Writing.Words(c.Bars).Contains("company directory", StringComparison.Ordinal), "without any details the message says why it has no signature", Writing.Words(c.Bars)); await w.Desk.DiscardAsync(c.Id);
        }
    }
}
