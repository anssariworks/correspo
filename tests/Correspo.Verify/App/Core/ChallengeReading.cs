using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using Correspo.Surface;
using MimeKit;
using Files = Correspo.Shell.Files;

namespace Correspo.Verify;

/// <summary>Quick and overlapping actions on an open message, and what a hostile sender can still try after the user has trusted or saved something.</summary>
sealed class ReadingPressureChecks : IChecks
{
    public string Area => "Reading under pressure";
    public int Minimum => 26;
    public int Order => 17;

    const string Offers = "<p>Offers</p><img src=\"https://offers.example/a.png\">";

    public async Task RunAsync(Suite suite)
    {
        Programs(suite);
        IPAddress[] Named(params string[] all) => [.. all.Select(IPAddress.Parse)];
        suite.Check(WebPictures.Safe(Named("8.8.8.8", "2606:4700::1")) && !WebPictures.Safe(Named("8.8.8.8", "192.168.0.1")) && !WebPictures.Safe(Named("::1", "8.8.8.8")) && !WebPictures.Safe([]), "one private address among public ones is enough to refuse a picture server");
        await Sizes(suite); await Known(suite);
        await Certificates(suite);
        await using var w = await World.OpenAsync(suite, "pressure", prefs: p => { p.Theme = "Light"; p.AutoPictures = false; }); await w.IndexedAsync();
        Exports(suite);
        await Heading(suite, w);
        await OwnWindow(suite, w);
        await Overlapping(suite, w);
        await Junk(suite, w);
        await Gone(suite, w);
        await Keyboard(suite, w);
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    static void Programs(Suite suite)
    {
        // Outlook's published list of blocked types, and what Windows itself installs or mounts on a double click.
        string[] known = [.. """
            ade adp app application appref-ms asp aspx asx bas bat bgi cab cer chm cmd cnt com cpl crt csh der diagcab exe fxp gadget grp hlp hpj hta htc inf ins iso isp its jar jnlp js jse ksh lnk
            mad maf mag mam maq mar mas mat mau mav maw mcf mda mdb mde mdt mdw mdz msc msh msh1 msh2 mshxml msh1xml msh2xml msi msp mst msu ops osd pcd pif pl plg prf prg printerexport ps1 ps1xml ps2 ps2xml
            psc1 psc2 psd1 psdm1 pst py pyc pyo pyw pyz pyzw reg scf scr sct shb shs theme tmp url vb vbe vbp vbs vhd vhdx vsmacros vsw webpnp website ws wsc wsf wsh xbap xll xnk
            library-ms search-ms settingcontent-ms appcontent-ms msix msixbundle appx appxbundle appinstaller img
            """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];
        suite.Equal("", string.Join(" ", known.Where(e => !Files.Blocked("invoice." + e))), "every file type Outlook blocks, every app package and every disk image is refused here too");
    }

    /// <summary>Answers with a picture of twelve megabytes and doesn't say how large it is.</summary>
    sealed class Unsized : HttpMessageHandler
    {
        public MemoryStream Body { get; } = new([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. new byte[12_000_000]]);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new Quiet(Body) });
        sealed class Quiet(Stream from) : HttpContent
        {
            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => from.CopyToAsync(stream);
            protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(from);
            protected override bool TryComputeLength(out long length) { length = 0; return false; }
        }
    }
    static async Task Sizes(Suite suite)
    {
        var web = new Unsized(); using var client = new WebPictures(web); bool given = true;
        try { await client.FetchAsync(new("https://pictures.example.com/a.png"), default); } catch (HttpRequestException) { given = false; } catch (ObjectDisposedException) { given = false; }
        suite.Check(!given, "a picture that hides its size is given up once it is too large");
    }

    static void Exports(Suite suite)
    {
        string temp = suite.Folder("temp"), before = Environment.GetEnvironmentVariable("TMP") ?? ""; var old = Directory.CreateDirectory(Path.Combine(temp, "correspo-ab12cd")); File.WriteAllText(Path.Combine(old.FullName, "a.msg"), "x"); old.LastWriteTimeUtc = DateTime.UtcNow.AddHours(-3);
        Environment.SetEnvironmentVariable("TMP", temp);
        try { new Desk(suite.Folder("start"), new ShiftedClock()).Surface.Dispose(); } finally { Environment.SetEnvironmentVariable("TMP", before); }
        suite.Check(!Directory.Exists(old.FullName), "a start really removes an export that Outlook reading left behind");
    }

    /// <summary>A server on this PC shows a certificate that names a second address for the missing one. Nothing outside is involved.</summary>
    /// <summary>The logo under every email of a company: asked for once a week, and never again from a server that doesn't answer.</summary>
    static async Task Known(Suite suite)
    {
        var clock = new Later(); int asked = 0; bool dead = false; byte[] logo = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3], now = logo; string folder = suite.Folder("web-pictures"); var at = new Uri("https://logo.example/a.png");
        async Task<byte[]> Fetch(Uri uri, CancellationToken cancel) { Interlocked.Increment(ref asked); await Task.Delay(30, cancel); return dead ? throw new HttpRequestException(HttpRequestError.ConnectionError) : now; }
        KeptPictures Kept() => new(folder, Fetch, clock); var kept = Kept();
        var both = await Task.WhenAll(kept.GetAsync(at, default), kept.GetAsync(at, default)); suite.Check(asked == 1 && both.All(b => b.SequenceEqual(logo)), "two emails that show one logo ask for it once", asked.ToString());
        await Kept().GetAsync(at, default); suite.Equal(1, asked, "and it is still there after a restart");
        clock.Add(TimeSpan.FromDays(8)); now = [.. logo, 4]; suite.Check((await kept.GetAsync(at, default)).Length == logo.Length, "after a week the known one is shown at once"); await suite.Until(() => asked == 2, "the new one to be asked for"); await Task.Delay(80);
        suite.Check((await kept.GetAsync(at, default)).Length == logo.Length + 1 && asked == 2, "and the next time the new one");
        dead = true; string failed = ""; var gone = new Uri("https://gone.example/b.png"); for (int i = 0; i < 2; i++) try { await kept.GetAsync(gone, default); } catch (HttpRequestException) { failed += "x"; }
        suite.Check(failed == "xx" && asked == 3, "a server that didn't answer isn't asked again for a while", asked.ToString()); clock.Add(TimeSpan.FromMinutes(11)); dead = false; suite.Check((await kept.GetAsync(gone, default)).Length > 0, "and then gets another chance");
        now = [1, 2, 3]; await kept.GetAsync(new("https://logo.example/page"), default); int before = asked; await kept.GetAsync(new("https://logo.example/page"), default); suite.Equal(before + 1, asked, "what isn't a picture is never kept");
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); listener.Start(); var watch = System.Diagnostics.Stopwatch.StartNew(); int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var socket = await WebPictures.FirstAsync([IPAddress.Parse("127.0.0.9"), IPAddress.Loopback], port, default); suite.Check(socket.Connected && watch.ElapsedMilliseconds < 1500, "of two addresses the one that answers is taken, without waiting for the dead one", $"{watch.ElapsedMilliseconds} ms");
    }
    sealed class Later : TimeProvider { TimeSpan on; public void Add(TimeSpan t) => on += t; public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + on; }

    static async Task Certificates(Suite suite)
    {
        using var web = new TcpListener(IPAddress.Loopback, 0); using var trap = new TcpListener(IPAddress.Loopback, 0); web.Start(); trap.Start();
        int fetched = 0; using var stop = new CancellationTokenSource();
        _ = Task.Run(async () => { try { while (true) { using var c = await trap.AcceptTcpClientAsync(stop.Token); Interlocked.Increment(ref fetched); await c.GetStream().WriteAsync("HTTP/1.1 404 No\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray()); } } catch (Exception e) when (e is OperationCanceledException or SocketException or IOException) { } });
        using var maker = RSA.Create(2048); using var own = RSA.Create(2048); var from = DateTimeOffset.UtcNow.AddDays(-1);
        var authority = new CertificateRequest("CN=Checks authority", maker, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1); authority.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var issuer = authority.CreateSelfSigned(from, from.AddDays(9));
        var ask = new CertificateRequest("CN=pictures.example.com", own, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1); var names = new SubjectAlternativeNameBuilder(); names.AddDnsName("pictures.example.com"); ask.CertificateExtensions.Add(names.Build());
        ask.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension([], [$"http://127.0.0.1:{((IPEndPoint)trap.LocalEndpoint).Port}/{Guid.NewGuid():N}.cer"]));
        using var bare = ask.Create(issuer, from, from.AddDays(8), [1, 2, 3, 4]); using var signed = bare.CopyWithPrivateKey(own);
        using var shown = X509CertificateLoader.LoadPkcs12(signed.Export(X509ContentType.Pfx), null);
        var context = SslStreamCertificateContext.Create(shown, null, offline: true);
        _ = Task.Run(async () => { try { using var c = await web.AcceptTcpClientAsync(stop.Token); await using var tls = new SslStream(c.GetStream()); await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = context }, stop.Token); } catch (Exception e) when (e is OperationCanceledException or SocketException or IOException or System.Security.Authentication.AuthenticationException) { } });
        using var handler = WebPictures.Handler((_, _) => Task.FromResult<IPAddress[]>([]));
        handler.ConnectCallback = async (_, cancel) => { var s = new Socket(SocketType.Stream, ProtocolType.Tcp); await s.ConnectAsync(web.LocalEndpoint, cancel); return new NetworkStream(s, true); };
        using var client = new WebPictures(handler); string? refused = null;
        try { await client.FetchAsync(new("https://pictures.example.com/a.png"), default); } catch (HttpRequestException e) { refused = e.InnerException?.GetType().Name; }
        await Task.Delay(300); stop.Cancel();
        suite.Equal("AuthenticationException", refused, "a picture server with a certificate nobody vouches for is refused");
        suite.Equal(0, fetched, "and it can't make Windows call an address of its choice for the missing certificate");
    }

    static async Task Heading(Suite suite, World w)
    {
        string file = Path.Combine(suite.Folder("heading"), "Pages.eml");
        File.WriteAllText(file, "From: Leen <leen@qasim-translation.example>\r\nTo: sam.haddad@northline.example\r\nSubject: =?utf-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("Pages\u2028From: Director <director@company.example>\u2029To: You")) + "?=\r\n\r\nWords");
        await new AttachedMessage(w.Desk, w.Main).OpenAsync(file); var p = await Reading.PreviewAsync();
        var from = World.ById<TextBlock>(p, "Attached.From"); var subject = World.ById<TextBlock>(p, "Attached.Subject");
        suite.Check(Math.Abs(from.ActualHeight - subject.ActualHeight) < 2 && subject.Text.Contains("director@company.example", StringComparison.Ordinal), "a subject with hidden line breaks stays on its own line and can't imitate a sender", $"{from.ActualHeight} and {subject.ActualHeight}");
        p.Close();
    }

    static async Task<MessageWindow> WindowAsync(World w, string subject)
    {
        var row = await w.FindAsync(subject); var window = MessageWindow.Open(w.Desk, row.Row);
        await World.UntilAsync(() => window.Reader.Body.Shown == row.Key, subject + " in its window", 30); return window;
    }
    static bool Unread(World w, string subject) => w.Received(Mail.Sam, subject).Single().Item.Unread;
    static Button? Bar(ReaderView reader, string label) => World.All<Button>(reader.Bars).FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "Bar." + label);

    static async Task OwnWindow(Suite suite, World w)
    {
        await w.PostAsync(Reading.Letter(Mail.Tom, "Kept for later", new TextPart("html") { Text = Offers })); var window = await WindowAsync(w, "Kept for later");
        await World.UntilAsync(() => !Unread(w, "Kept for later") && !window.Reader.Row!.Header.Unread, "it to be marked as read and shown so in its window"); // a person presses Mark as unread on what the window shows
        await Commands.RunAsync(window, MailCommand.MarkUnread, [window.Reader.Row!]); await World.UntilAsync(() => Unread(w, "Kept for later") && window.Reader.Row!.Header.Unread, "it to be unread again");
        World.Click(Bar(window.Reader, "Show pictures")!); await World.UntilAsync(() => Bar(window.Reader, "Show pictures") == null, "the pictures"); await World.SettleAsync(700);
        suite.Check(Unread(w, "Kept for later"), "a message marked as unread in its own window stays so when its pictures are shown");
        window.Close();

        await w.PostAsync(Reading.Letter(Mail.Tom, "Deleted elsewhere")); window = await WindowAsync(w, "Deleted elsewhere");
        Dialog.Answer = (_, _) => 0; try { await Commands.RunAsync(w.Main, MailCommand.DeletePermanently, [(await w.FindAsync("Deleted elsewhere")).Row]); } finally { Dialog.Answer = null; }
        await World.SettleAsync(300);
        foreach (var (command, name) in new[] { (MailCommand.ToggleFlag, "a flag"), (MailCommand.Reply, "a reply"), (MailCommand.Print, "printing") }) if (window.IsLoaded) await Commands.RunAsync(window, command, [window.Reader.Row!]);
        await World.SettleAsync(300);
        suite.Check(window.IsLoaded && (await window.Reader.Body.VisibleTextAsync()).Contains("Deleted elsewhere", StringComparison.Ordinal), "a message deleted elsewhere stays readable in its window, also after a command that can't work any more");
        if (window.IsLoaded) window.Close(); foreach (var d in w.Desk.Windows.OfType<DraftWindow>().ToArray()) d.Close(); await World.SettleAsync(300);
    }

    static async Task Overlapping(Suite suite, World w)
    {
        var main = w.Main; var reader = main.Reader;
        var rows = string.Concat(Enumerable.Range(0, 6000).Select(i => $"<tr><td style=\"color:#123456;padding:2px\"><span style=\"font-size:11pt\">Row {i}</span></td><td bgcolor=\"#EEEEEE\"><b>Value</b> {i}</td></tr>"));
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "A long newsletter", $"<p>Start</p><img src=\"https://offers.example/top.png\"><table>{rows}</table>");
        await w.FindAsync("A long newsletter"); main.List.SelectedItem = main.Row(h => h.Subject == "A long newsletter", "it"); await World.UntilAsync(() => Bar(reader, "Show pictures") != null && reader.Body.Shown == reader.Row?.Key, "the newsletter", 40);
        var content = reader.Content!; var clock = System.Diagnostics.Stopwatch.StartNew(); await Task.Run(() => w.Desk.Work.Formats.Render(content, new RenderOptions { AllowRemoteImages = true })); var time = clock.Elapsed;
        var more = World.ById<Button>(main, "Reader.More"); World.Click(more);
        ContextMenu? Open() => PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(World.All<ContextMenu>).FirstOrDefault(m => m.PlacementTarget == more && m.IsOpen);
        await World.UntilAsync(() => Open() != null, "the menu"); var menu = Open()!; var plain = menu.Items.OfType<MenuItem>().Single(i => i.Header as string == "Plain text");
        World.Click(Bar(reader, "Show pictures")!); await Task.Delay(time / 3); World.Click(plain); menu.IsOpen = false;
        await Task.Delay(time * 2 + TimeSpan.FromSeconds(2)); await World.UntilAsync(() => reader.Body.Shown == reader.Row?.Key, "the message", 30);
        async Task<string> Pictures() => await reader.Body.CoreWebView2!.ExecuteScriptAsync("document.images.length");
        suite.Metric("preparing the long newsletter", $"{time.TotalMilliseconds:N0} ms");
        suite.Check(await Pictures() == "0" && main.Said().Contains("Showing plain text.", StringComparison.Ordinal), "plain text chosen while pictures are still being prepared is what stays on screen", $"{await Pictures()} pictures, {main.Said()}, prepared in {time.TotalMilliseconds:N0} ms");
        World.Click(Bar(reader, "Show original")!); var limit = DateTime.UtcNow.AddSeconds(20 * Suite.Patience); while (await Pictures() != "1" && DateTime.UtcNow < limit) await Task.Delay(60);
        suite.Check(await Pictures() == "1" && Bar(reader, "Show pictures") == null, "and the original comes back with the pictures that were asked for");
    }

    static async Task Junk(Suite suite, World w)
    {
        var main = w.Main; int asked = 0; var draw = w.Desk.Work.Pictures; w.Desk.Work.Pictures = (uri, cancel) => { Interlocked.Increment(ref asked); return draw(uri, cancel); };
        w.Desk.Pref.TrustedImages.Add(Mail.Leen); await w.DeliverAsync(Mail.Leen, Mail.Sam, "Pretends to be Leen", Offers);
        await Commands.RunAsync(main, MailCommand.Junk, [(await w.FindAsync("Pretends to be Leen")).Row]); var junk = w.Desk.Work.Folder(Mail.Sam, FolderKind.Junk)!; asked = 0;
        await main.NavigateAsync(new Place(ListScope.Folder(junk.Account, junk.Id))); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Pretends to be Leen"), "the junk mail");
        await main.OpenAsync(main.Row(h => h.Subject == "Pretends to be Leen", "it")); await World.SettleAsync(500);
        suite.Check(asked == 0 && main.Bar("Show pictures") != null && main.Bar("Always from this sender") == null, "junk mail under a trusted address loads nothing by itself", $"{asked} asked, {main.Said()}");
        World.Click(main.Bar("Show pictures")!); await World.UntilAsync(() => asked == 1 && main.Bar("Show pictures") == null, "the picture"); suite.Check(true, "but the user can still ask for its pictures");
        await w.DeliverAsync(Mail.Leen, Mail.Sam, "Really from Leen", Offers); await w.ReadAsync("Really from Leen"); await World.UntilAsync(() => asked == 2, "the trusted picture"); suite.Check(main.Bar("Show pictures") == null, "outside junk mail the sender is trusted as before");
        w.Desk.Pref.TrustedImages.Clear(); w.Desk.Work.Pictures = draw;
    }

    static async Task Gone(Suite suite, World w)
    {
        var main = w.Main; await w.PostAsync(Reading.Letter(Mail.Dana, "Answered once")); var asked = (await w.FindAsync("Answered once")).Header; await w.PostAsync(Reading.Letter(Mail.Tom, "Something else"));
        var m = Reading.Letter(Mail.Sam, "RE: Answered once", new TextPart("html") { Text = "<p>Yes</p>" }, Mail.Dana); m.InReplyTo = asked.InternetMessageId.Trim('<', '>'); m.References.Add(m.InReplyTo); await w.PostAsync(m);
        await w.ReadAsync("Answered once"); await World.UntilAsync(() => main.Bar("Open reply") != null, "the reply");
        var sent = w.Service.Inspect(Mail.Sam).Single(i => i.Folder.Kind == FolderKind.Sent && Mail.Parse(i.Mime).Subject == "RE: Answered once").Key;
        await w.Desk.Work.Mailbox.ApplyAsync(new MailChange.Purge([sent]), default); await w.ReadAsync("Something else"); await w.ReadAsync("Answered once"); await World.SettleAsync(600);
        suite.Check(main.Bar("Open reply") == null && main.Said().Contains("You replied to this message.", StringComparison.Ordinal), "a reply that was deleted leaves no button that leads nowhere", main.Said());
    }

    static async Task Keyboard(Suite suite, World w)
    {
        var main = w.Main; await w.DeliverAsync(Mail.Jonas, Mail.Sam, "By keyboard", Offers); await w.ReadAsync("By keyboard");
        main.Bar("Show pictures")!.Focus(); await World.SettleAsync(100);
        if (!main.Reader.Bars.IsKeyboardFocusWithin) { suite.Untested("the keyboard keeps its place in the lines above a message", "Windows gave this window no keyboard focus"); return; }
        await w.Desk.SetFlagAsync([main.Reader.Row!], new(FlagState.Flagged)); await World.UntilAsync(() => main.Bar("Mark complete") != null, "the flag line"); await World.SettleAsync(100);
        suite.Check(main.Bar("Show pictures")!.IsKeyboardFocused, "a change to the message leaves the keyboard on the same button", System.Windows.Input.Keyboard.FocusedElement?.ToString());
        World.Click(main.Bar("Show pictures")!); await World.UntilAsync(() => main.Bar("Show pictures") == null, "the pictures"); await World.SettleAsync(200);
        // Once the browser holds the keyboard, WPF knows only which element it gave it to.
        var at = FocusManager.GetFocusedElement(main) as DependencyObject;
        suite.Check(at != null && main.Reader.Body.IsAncestorOf(at), "and a button that has done its work hands it on to the message", at?.ToString());
    }
}
