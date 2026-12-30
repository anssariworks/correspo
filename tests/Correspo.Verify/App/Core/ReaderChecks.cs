using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Correspo.Shell;
using Correspo.Surface;
using MimeKit;

namespace Correspo.Verify;

/// <summary>Emails built the different ways real mail is built, all invented, and what a check needs to look into the page that shows them.</summary>
static class ReaderMail
{
    public const string Plain = "Thursday at the harbour office", Simple = "Signage proofs, second round", Letter = "Northline monthly letter", Card = "Your booking at the Quay Rooms",
        Chain = "Lettering for the east gate", Arabic = "ملاحظات على لوحة المدخل", Long = "Notes from the site walk with everyone who came along, what we agreed about the east gate, the car park signs and the lettering for the quay, and what is still open";
    public static readonly string[] Six = [Plain, Simple, Letter, Card, Chain, Arabic];
    /// <summary>Every colour the simple email was written in. A reply, a forward, a saved file and a print must carry exactly these.</summary>
    public static readonly string[] Written = ["#1F497D", "#C00000", "#FFF2CC", "#7F6000"];

    public const string SimpleHtml ="<p style=\"color:#1F497D\">Dear Sam,</p><p>The second round is <b style=\"color:#C00000\">due on Friday</b>. See <a href=\"https://northline.example/proofs\">the proofs</a>.</p><p style=\"background-color:#FFF2CC;color:#7F6000\">Please check the opening hours on panel four.</p>";
    const string LetterHtml = "<div style=\"background:#f4f4f4;padding:16px\"><table width=\"600\" bgcolor=\"#ffffff\" cellpadding=\"12\" style=\"border-collapse:collapse\"><tr><td style=\"background:#0B5394;color:#ffffff;font-size:22px\">Northline monthly</td></tr>" +
        "<tr><td style=\"color:#444444\"><h2 style=\"color:#0B5394\">Three new routes</h2><p>The harbour walk opens in spring. <a href=\"https://northline.example/routes\">Read the plans</a></p><p style=\"background:#FFF2CC;color:#7F6000;padding:8px\">Offer: the printed map is free this month.</p>" +
        "<table width=\"100%\"><tr><td bgcolor=\"#DDEBF7\" style=\"color:#1F3864\">Route 01<br>Quay to lighthouse</td><td bgcolor=\"#E2EFDA\" style=\"color:#375623\">Route 02<br>Old town</td></tr></table></td></tr>" +
        "<tr><td bgcolor=\"#eeeeee\"><font color=\"#888888\" size=\"1\">You get this letter because you asked for it at northline.example.</font></td></tr></table></div>";
    const string ChainHtml = "<p>Agreed, the serif it is.</p><blockquote style=\"border-left:3px solid #4472C4;margin:0;padding-left:10px;color:#1F497D\"><p>Marcus wrote: the serif reads better from the road.</p>" +
        "<blockquote style=\"border-left:3px solid #C55A11;margin:0;padding-left:10px;color:#833C0B\"><p>Tom wrote: shall we keep the sans for the small panels?</p></blockquote></blockquote><hr style=\"border:none;border-top:1px solid #E1E1E1\"><p style=\"color:#7F7F7F;font-size:12px\">Dana Whitfield · Northline Studio</p>";
    const string ArabicHtml = "<div dir=\"rtl\" style=\"background-color:#ffffff;color:#222222\"><p>مرحباً سام،</p><p>راجعنا لوحة المدخل ولدينا <span style=\"color:#C00000\">ثلاث ملاحظات</span> على الألوان.</p><p style=\"background-color:#E2EFDA;color:#375623\">الموعد النهائي يوم الخميس.</p><p><a href=\"https://northline.example/board\">صفحة المشروع</a></p></div>";

    /// <summary>A small drawing: a disc and two bars in one colour, on paper or on nothing.</summary>
    public static byte[] Drawing(Color ink, Color? paper)
    {
        var visual = new DrawingVisual(); var brush = new SolidColorBrush(ink);
        using (var d = visual.RenderOpen())
        {
            if (paper is { } p) d.DrawRectangle(new SolidColorBrush(p), null, new Rect(0, 0, 168, 48));
            d.DrawEllipse(brush, null, new Point(24, 24), 16, 16); d.DrawRectangle(brush, null, new Rect(52, 12, 104, 9)); d.DrawRectangle(brush, null, new Rect(52, 28, 68, 9));
        }
        var bitmap = new RenderTargetBitmap(168, 48, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var bytes = new MemoryStream(); encoder.Save(bytes); return bytes.ToArray();
    }

    static MimeMessage Mime(string from, string name, string subject, MimeEntity body) { var m = Reading.Letter(from, subject, body); m.From.Clear(); m.From.Add(new MailboxAddress(name, from)); return m; }
    static TextPart Html(string html) => new("html") { Text = html };

    public static async Task DeliverAsync(World w)
    {
        await w.PostAsync(Mime(Mail.Jonas, "Jonas Berg", Plain, new TextPart("plain") { Text = "Hello Sam,\n\nThursday at ten suits us. We meet at the harbour office, second floor.\nBring the panel samples if they are ready.\n\nJonas" }));
        await w.PostAsync(Mime(Mail.Dana, "Dana Whitfield", Simple, Html(SimpleHtml)));
        await w.PostAsync(Mime(Mail.Priya, "Northline Studio", Letter, Html(LetterHtml)));
        // A booking card with white set inline everywhere, and a signature with three pictures: a dark logo on nothing, a light one on nothing, and one with paper of its own.
        var card = new BodyBuilder();
        string Add(string name, byte[] bytes) { var part = card.LinkedResources.Add(name, bytes, new ContentType("image", "png")); part.ContentId = name + "@checks.example"; return part.ContentId; }
        string dark = Add("mark-dark.png", Drawing(Color.FromRgb(0x1B, 0x1B, 0x1B), null)), light = Add("mark-light.png", Drawing(Color.FromRgb(0xF5, 0xF5, 0xF5), null)), whole = Add("mark-paper.png", Drawing(Color.FromRgb(0x1B, 0x1B, 0x1B), Colors.White));
        card.HtmlBody = "<div style=\"background-color:#ffffff;color:#222222\"><table style=\"background-color:#ffffff;border:1px solid #D9D9D9\" cellpadding=\"10\"><tr><td style=\"background-color:#ffffff;color:#000000\"><b>Quay Rooms</b><br>Room 3, Thursday 14 January, 10:00 to 12:00</td></tr>" +
            "<tr><td style=\"background-color:#ffffff;color:#595959\">Booked by Leen Sarraf. <a href=\"https://quayrooms.example/booking\" style=\"color:#0563C1\">Change the booking</a></td></tr></table>" +
            $"<p style=\"color:#7F7F7F\">Leen Sarraf<br>Quay Rooms</p><p><img src=\"cid:{dark}\" width=\"168\" height=\"48\"> <img src=\"cid:{light}\" width=\"168\" height=\"48\"> <img src=\"cid:{whole}\" width=\"168\" height=\"48\"></p></div>";
        await w.PostAsync(Mime(Mail.Leen, "Leen Sarraf", Card, card.ToMessageBody()));
        await w.PostAsync(Mime(Mail.Dana, "Dana Whitfield", Chain, Html(ChainHtml)));
        await w.PostAsync(Mime(Mail.Leen, "لين صراف", Arabic, Html(ArabicHtml)));
    }

    /// <summary>A file, a picture that Outlook left when its text was deleted, and an icon as Teams leaves them.</summary>
    public static MimeMessage Orphans()
    {
        const string id = "5b1f7c60-2f0e-4a51-9f3f-0a4a7f1f2b11"; var all = new Multipart("related") { Html("<p>The plan is attached.</p>") };
        foreach (var (name, content) in new[] { ("image010.png", "image010.png@01DC75A0.B2C3D4E0"), (id, id) }) all.Add(new MimePart("image", "png") { ContentId = content, FileName = name, ContentDisposition = new ContentDisposition(ContentDisposition.Inline), ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(Drawing(Colors.Teal, null))) });
        return Mime(Mail.Dana, "Dana Whitfield", "Left behind", new Multipart("mixed") { all, new MimePart("application", "pdf") { FileName = "Plan.pdf", ContentDisposition = new ContentDisposition(ContentDisposition.Attachment), ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(new byte[900])) } });
    }

    /// <summary>Runs host script in the page of a reader and returns its answer as text.</summary>
    public static async Task<string> PageAsync(this MailReaderView view, string code) => JsonSerializer.Deserialize<string>(await view.CoreWebView2!.ExecuteScriptAsync($"String({code})")) ?? "";
    public static Task<string> PaperAsync(this MailReaderView view) => view.PageAsync("getComputedStyle(document.body).backgroundColor");

    /// <summary>The worst contrast between any text on the page and the colour really painted behind it, and how many texts were measured.</summary>
    public static async Task<(double Worst, int Texts)> ContrastAsync(this MailReaderView view)
    {
        var parts = (await view.PageAsync("""
            (() => { const f = v => { v /= 255; return v <= .04045 ? v / 12.92 : Math.pow((v + .055) / 1.055, 2.4) }, lum = c => .2126 * f(c[0]) + .7152 * f(c[1]) + .0722 * f(c[2]), rgb = s => (s.match(/[\d.]+/g) || []).map(Number);
              const back = e => { for (; e; e = e.parentElement) { const s = getComputedStyle(e); if (s.backgroundImage !== 'none') return null; const c = rgb(s.backgroundColor); if (c.length === 3 || c[3] > .5) return c; } return rgb(getComputedStyle(document.documentElement).backgroundColor) };
              let worst = 21, n = 0; const w = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
              for (let t; t = w.nextNode();) { if (!t.data.trim()) continue; const e = t.parentElement, b = back(e); if (!b) continue; const a = lum(rgb(getComputedStyle(e).color)), z = lum(b); n++; worst = Math.min(worst, (Math.max(a, z) + .05) / (Math.min(a, z) + .05)); }
              return worst.toFixed(3) + '|' + n })()
            """)).Split('|');
        return (double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), int.Parse(parts[1]));
    }
    public static bool IsDark(string rgb) => Regex.Matches(rgb, @"\d+").Select(m => int.Parse(m.Value)).Take(3).ToArray() is [var r, var g, var b] && r + g + b < 3 * 70;
    public static string Rgb(string key) { var c = ((SolidColorBrush)Application.Current.Resources[key]).Color; return $"rgb({c.R}, {c.G}, {c.B})"; }
    public static void Toggle(ToggleButton button) => ((IToggleProvider)new ToggleButtonAutomationPeer(button)).Toggle();
    public static void Point(UIElement at, bool over) => at.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = over ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });
}

/// <summary>The header of the reader: recipients on their own lines, the subject as the way to the whole correspondence, and bars with real buttons.</summary>
sealed class ReaderChecks : IChecks
{
    public string Area => "Reader";
    public int Minimum => 41;
    public int Order => 21;
    public TimeSpan Limit => TimeSpan.FromMinutes(5);
    const string Proofs = "Harbour signage proofs", Lone = "Keys for the store room", Many = "Site walk on Tuesday";

    public async Task RunAsync(Suite suite)
    {
        try { await HeaderAsync(suite); }
        finally { FrameWindow.ForcedTextScale = null; }
        await LeftoversAsync(suite);
    }

    static async Task LeftoversAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "leftovers"); var reader = w.Main.Reader;
        // Pictures that an earlier writer left behind: out of the way, and there for whoever wants to see them.
        await w.PostAsync(ReaderMail.Orphans()); await w.ReadAsync("Left behind"); await World.UntilAsync(() => reader.HeaderSubject == "Left behind", "the email with leftovers"); await World.SettleAsync(250);
        MenuItem? Spare() => reader.Menu(reader.Row!).OfType<MenuItem>().FirstOrDefault(i => AutomationProperties.GetAutomationId(i) == "Reader.Menu.Unused"); void Toggle() => Spare()!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        suite.Check(reader.Files.Items is [{ Name: "Plan.pdf" }] && Spare()?.Header as string == "Show 2 pictures the text doesn't use", "pictures without a place in the text aren't listed as files, and the menu says that they are there", $"{string.Join(", ", reader.Files.Items.Select(i => i.Name))}; {Spare()?.Header}");
        Toggle(); await World.SettleAsync(100); suite.Check(reader.Files.Items.Count == 3 && Spare()?.IsChecked == true, "one click lists them", string.Join(", ", reader.Files.Items.Select(i => i.Name))); Toggle(); await World.SettleAsync(100); suite.Equal(1, reader.Files.Items.Count, "and one more puts them away");
    }
    static async Task HeaderAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "reader", prefs: p => { p.Theme = "Light"; p.AccountsHidden = true; }); var main = w.Main; var reader = main.Reader;
        foreach (var from in new[] { Mail.Dana, Mail.Marcus, Mail.Dana }) await w.DeliverAsync(from, Mail.Sam, Proofs, "<p>Proof round for the harbour signs.</p>");
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, Lone, "<p>The keys are at the front desk.</p>"); await w.DeliverAsync(Mail.Tom, Mail.Sam, "", "<p>Sent without a subject.</p>");
        await w.PostAsync(Reading.Letter(Mail.Marcus, ReaderMail.Long)); await w.PostAsync(Reading.Letter(Mail.Leen, "اجتماع الموقع يوم الثلاثاء مع Northline Studio"));
        var walk = Reading.Letter(Mail.Dana, Many, new TextPart("html") { Text = "<p>We meet at the east gate at nine.</p>" }); walk.From.Clear(); walk.From.Add(new MailboxAddress("Dana Whitfield", Mail.Dana)); walk.To.Clear();
        walk.To.Add(new MailboxAddress("Sam Haddad", Mail.Sam)); walk.To.Add(new MailboxAddress("Marcus Lee of the Northline Projects Office", Mail.Marcus)); walk.To.Add(new MailboxAddress("Tom Okafor of the Harbour Authority Works Department", Mail.Tom)); walk.To.Add(new MailboxAddress("Priya Nair at the Quay Rooms Front Desk", Mail.Priya));
        walk.Cc.Add(new MailboxAddress("Jonas Berg of Berg and Daughters Signwriters", Mail.Jonas)); walk.Cc.Add(new MailboxAddress("Leen Sarraf of the Old Town Traders Association", Mail.Leen));
        await w.PostAsync(walk);

        // ---- To and Cc ----
        await w.ReadAsync(Many); await World.SettleAsync(200);
        TextBlock Text(string id) => World.ById<TextBlock>(reader, id); ReadText List(string id) => World.ById<ReadText>(reader, id); var (to, cc) = (List("Reader.To"), List("Reader.Cc"));
        double Y(FrameworkElement e) => e.TranslatePoint(new(), reader).Y; double X(FrameworkElement e) => e.TranslatePoint(new(), reader).X;
        var labels = World.All<TextBlock>(World.ById<Grid>(reader, "Reader.People")).Where(t => t.IsVisible && t.Text is "To" or "Cc").ToList();
        suite.Check(to.IsVisible && cc.IsVisible && Y(cc) >= Y(to) + to.ActualHeight && labels.Count == 2 && Math.Abs(X(labels[0]) - X(labels[1])) < .5 && Math.Abs(X(to) - X(cc)) < .5, "To and Cc stand on separate lines, each with its own label, in one column", string.Join(" / ", reader.Recipients));
        var more = Regex.Match(to.Text, @" \+(\d+)$");
        suite.Check(more.Success && to.Text.Split(", ").Length + int.Parse(more.Groups[1].Value) == 4 && to.ActualWidth <= World.ById<Grid>(reader, "Reader.People").ActualWidth && !to.Text.Contains('@'), "a long line shows the names that fit and ends in how many more there are", to.Text);
        suite.Check(to.Text.StartsWith("You", StringComparison.Ordinal), "my own name among the recipients reads You", to.Text);
        {
            var (name, mail, date) = (Text("Reader.From"), Text("Reader.Address"), Text("Reader.Date")); var probe = new TextBlock { Text = mail.Text, FontSize = mail.FontSize, FontFamily = mail.FontFamily }; probe.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            suite.Check(name.Text == "Dana Whitfield" && mail.Text == Mail.Dana && mail.IsVisible && mail.ActualWidth >= probe.DesiredSize.Width - .5 && X(mail) >= X(name) + name.ActualWidth && X(date) >= X(mail) + mail.ActualWidth && date.Text == When.Long(reader.Row!.Header.Date) && ReaderView.Initials("marcus.oyelaran@cove.example") == "MO",
                "with room for it the sender's line says the name, the whole address and the whole date, and a bare address gives its initials from the name in it, not from its domain", $"address {mail.ActualWidth:0.#} of {probe.DesiredSize.Width:0.#}, {ReaderView.Initials("marcus.oyelaran@cove.example")}");
        }
        var expand = reader.Expand; var lines = World.ById<Grid>(reader, "Reader.People"); var before = (X(expand), Y(expand), Y(World.ById<TextBlock>(reader, "Reader.Date")));
        suite.Check(ReferenceEquals(expand.Style, Application.Current.FindResource("Reveal")) && UI.Ancestor<ToggleButton>(lines) == expand && !World.All<TextBlock>(expand).Any(t => t.IsVisible && t.Text is Icons.ChevronRight or Icons.ChevronDown) && World.All<Border>(expand).All(b => b.BorderBrush is not SolidColorBrush { Color.A: > 0 }) && AutomationProperties.GetName(expand) == "Show all recipients",
            "the recipient lines themselves are what opens them: no arrow beside them, and no outline at rest");
        ReaderMail.Point(expand, true); await World.SettleAsync(50); var lit = World.All<Border>(expand).First().Background as SolidColorBrush; ReaderMail.Point(expand, false);
        suite.Check(expand.Cursor == System.Windows.Input.Cursors.Hand && expand.ActualWidth > lines.ActualWidth - 1 && KeyboardNavigation.GetAcceptsReturn(expand), "they can be pressed along their whole width, with the pointer or with Enter", $"{lit?.Color}");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "reader-header-collapsed-light.png"));
        ReaderMail.Toggle(expand); await World.SettleAsync(200);
        suite.Check(new[] { Mail.Sam, Mail.Marcus, Mail.Tom, Mail.Priya }.All(a => to.Text.Contains($"<{a}>")) && new[] { Mail.Jonas, Mail.Leen }.All(a => cc.Text.Contains($"<{a}>")) && !to.Text.Contains('+') && World.All<TextBlock>(World.ById<Grid>(reader, "Reader.People")).Any(t => t.IsVisible && t.Text == "Sent"), "pressing them opens To and Cc together, with every name and address", to.Text + " / " + cc.Text);
        {
            var grid = World.ById<Grid>(reader, "Reader.People"); TextBlock Label(string name) => World.All<TextBlock>(grid).First(t => t.IsVisible && t.Text == name);
            ReadText Said(string name) => World.All<ReadText>(grid).First(t => t.IsVisible && Grid.GetRow(t) == Grid.GetRow(Label(name)) && Grid.GetColumn(t) == 1);
            var names = new[] { "From", "Sent", "Received", "Folder" };
            suite.Check(names.All(n => Math.Abs(X(Label(n)) - X(Label("To"))) < .5 && Math.Abs(X(Said(n)) - X(to)) < .5 && Y(Label(n)) > Y(cc)) && Said("From").Text.Contains($"<{Mail.Dana}>", StringComparison.Ordinal) && Said("Sent").FontSize == to.FontSize,
                "the details below are lines of the same kind: their labels stand under To and Cc, their values under the names, and the sender's address is among them", string.Join(" / ", names.Select(n => $"{n} {X(Label(n)):0.#} {X(Said(n)):0.#}")) + $" against {X(Label("To")):0.#} {X(to):0.#}");
        }
        suite.Check(Math.Abs(X(expand) - before.Item1) < .5 && Math.Abs(Y(expand) - before.Item2) < .5 && AutomationProperties.GetName(expand) == "Show fewer details", "they begin where they began, so the same click closes them again", $"{X(expand)},{Y(expand)} was {before.Item1},{before.Item2}");
        await w.LooksAsync(main, suite, "reader-header-expanded");
        {
            // Marking with the mouse is the text box's own work. What matters here: a click still opens and closes, marked text stays open, and it can be copied.
            void Press(ReadText t) { MouseButtonEventArgs At(RoutedEvent e) => new(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = e }; t.RaiseEvent(At(UIElement.PreviewMouseLeftButtonDownEvent)); t.RaiseEvent(At(UIElement.PreviewMouseLeftButtonUpEvent)); }
            suite.Check(to.IsReadOnly && to.Cursor == Cursors.IBeam && Math.Abs(to.TranslatePoint(new(to.GetRectFromCharacterIndex(0).X, 0), reader).X - X(World.ById<TextBlock>(reader, "Reader.From"))) < 200, "the names are text that can be marked");
            to.Select(to.Text.IndexOf(Mail.Marcus, StringComparison.Ordinal), Mail.Marcus.Length); suite.Equal(Mail.Marcus, to.SelectedText, "one address can be marked on its own");
            suite.Check(string.Join("|", to.Items().OfType<MenuItem>().Select(i => i.Header)) is var offered && offered == "Copy|Copy all 6 recipients|Select all", "and the menu copies it, or everybody", offered);
            Press(to); await World.SettleAsync(100); suite.Check(expand.IsChecked == true, "the click that takes the mark away doesn't close the box");
            to.Select(0, 0); Press(to); await World.SettleAsync(100); suite.Check(expand.IsChecked == false, "a plain click on the names closes it"); Press(cc); await World.SettleAsync(100); suite.Check(expand.IsChecked == true, "and opens it");
        }
        ReaderMail.Toggle(expand); await World.SettleAsync(100); suite.Check(more.Value.Length > 0 && to.Text.EndsWith(more.Value, StringComparison.Ordinal) && to.ActualHeight < 24, "and closed, they are one line each again", to.Text);
        ReaderMail.Toggle(expand); await w.ReadAsync(Lone); await World.SettleAsync(150);
        suite.Check(expand.IsChecked == false && !to.Text.Contains('@') && !cc.IsVisible, "the next email starts closed, and without a Cc line when nobody was copied", string.Join(" / ", reader.Recipients));
        var icon = Application.Current.FindResource("Icon");
        suite.Check(reader.Actions.Children.OfType<Button>().Count(b => b.IsVisible) == 4 && reader.Actions.Children.OfType<Button>().Where(b => b.IsVisible).All(b => ReferenceEquals(b.Style, icon) && b.ActualWidth >= 38 && b.ActualHeight >= 38 && AutomationProperties.GetName(b).Length > 0 && b.ToolTip != null) && reader.Actions.Children.OfType<Button>().Where(b => b.IsVisible).Take(3).All(b => b.ActualWidth >= 56),
            "Reply, Reply All and Forward are wide and tall enough not to be missed, More stands beside them, and each has a name and a tooltip", string.Join(" ", reader.Actions.Children.OfType<Button>().Where(b => b.IsVisible).Select(b => $"{b.ActualWidth}x{b.ActualHeight}")));

        // ---- The subject as the way to the whole correspondence ----
        await w.ReadAsync(Proofs); await World.UntilAsync(() => reader.Linked, "the link"); await World.SettleAsync(150);
        var link = reader.Count; var title = World.ById<TextBlock>(reader, "Reader.Subject"); var tail = World.All<StackPanel>(title).First(); var pieces = tail.Children.OfType<TextBlock>().ToList();
        suite.Check(AutomationProperties.GetName(link) == "Show all 3 emails in this subject" && (string)link.ToolTip == "Show all 3 emails in this subject" && reader.HeaderSubject == Proofs, "the subject is a link that says what it does, and its tooltip says the same", AutomationProperties.GetName(link));
        suite.Check(World.All<ButtonBase>(World.ById<Button>(reader, "Reader.Whole")).Count() == 0 && pieces.All(p => !p.Focusable) && World.All<ButtonBase>(main).Count(b => AutomationProperties.GetAutomationId(b) == "Reader.Whole") == 1 && link.Cursor == Cursors.Hand && link.IsTabStop,
            "title, folder, number and chevron are one control with one hit area, and the pointer is a hand over it");
        suite.Check(pieces.Count == 4 && pieces.All(p => p.IsVisible) && pieces[1].Text == Icons.Folder && ReferenceEquals(pieces[1].Foreground, Application.Current.Resources["Accent"]) && pieces[2].Text == "3" && ReferenceEquals(pieces[2].Foreground, Application.Current.Resources["Sub"]) && pieces[2].FontWeight == FontWeights.Normal && pieces[2].FontSize < title.FontSize && title.FontWeight == FontWeights.SemiBold && pieces[3].Text == Icons.ChevronRight,
            "after the title come a folder in the accent colour, the number in the quiet colour and normal weight, and a small chevron");
        suite.Check(!reader.Underlined, "nothing is underlined at rest");
        ReaderMail.Point(link, true); bool over = reader.Underlined; ReaderMail.Point(link, false);
        suite.Check(over && !reader.Underlined, "the title is underlined while the pointer is over the link, and no longer after it has left");
        main.Activate(); Keyboard.Focus(link);
        if (!link.IsKeyboardFocused) suite.Untested("the title is underlined while the keyboard is on the link", "Windows didn't give the link the keyboard.");
        else { bool on = reader.Underlined; Keyboard.Focus(main.List); suite.Check(on && !reader.Underlined, "the title is underlined while the keyboard is on the link"); }
        await w.LooksAsync(main, suite, "reader-link");
        var open = reader.Row!.Key; World.Click(link);
        await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Subject && main.Rows.Count == 3, "the subject in the list"); await World.SettleAsync(250);
        suite.Check(await World.SoonAsync(() => reader.Row?.Key == open && reader.Body.Shown == open && main.Rows.All(r => r.Header.Subject == Proofs), 8), "the link opens the subject in the list and keeps the email that was open");
        suite.Check(!reader.Linked && !reader.Underlined && World.All<ButtonBase>(main).All(b => AutomationProperties.GetAutomationId(b) != "Reader.Whole") && pieces.Skip(1).All(p => !p.IsVisible) && reader.HeaderSubject == Proofs && title.Cursor != Cursors.Hand,
            "while the list shows that subject the title is plain text: no folder, no number, no chevron, no link");
        await main.OpenAsync(main.Rows.First(r => r.Key != open)); await World.SettleAsync(250);
        suite.Check(!reader.Linked && reader.HeaderSubject == Proofs, "and it stays plain for every other email of that subject");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "reader-link-listed-light.png"));
        await main.NavigateAsync(new Place(ListScope.Latest)); await w.ReadAsync(Proofs); await World.UntilAsync(() => reader.Linked, "the link again");
        suite.Check(reader.Linked && pieces.All(p => p.IsVisible), "back in Latest mail the same email has its link again");
        await w.ReadAsync(Lone); await World.UntilAsync(() => reader.Linked, "the link of a single email");
        suite.Equal("Show the only email in this subject", AutomationProperties.GetName(reader.Count), "a subject with one email says so");
        await main.OpenAsync(main.Row(h => h.Subject.Length == 0, "the email without a subject")); await World.SettleAsync(500);
        suite.Check(!reader.Linked && reader.HeaderSubject == "(No subject)" && pieces.Skip(1).All(p => !p.IsVisible) && World.Unhandled.Count == 0, "an email that belongs to no subject has a plain title and nothing fails", reader.HeaderSubject);
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "reader-link-none-light.png"));

        // ---- Long and right-to-left titles ----
        main.Width = 960; await World.SettleAsync(300); await w.ReadAsync(ReaderMail.Long); await World.UntilAsync(() => reader.Linked, "the link of the long title"); await World.SettleAsync(200);
        var host = (FrameworkElement)reader.Count.Parent; Rect Box(FrameworkElement e) => new(e.TranslatePoint(new(), reader), new Size(e.ActualWidth, e.ActualHeight)); var (whole, end) = (Box(title), Box(tail));
        suite.Check(title.ActualHeight is > 30 and <= 3 * 28 + 1 && end.Right <= Box(host).Right + .5 && end.Left >= whole.Left - .5 && end.Bottom >= whole.Bottom - 8 && pieces.All(p => p.IsVisible && Box(p).Right <= Box(host).Right + .5) && reader.HeaderSubject.EndsWith("open", StringComparison.Ordinal),
            "a long title wraps over at most three lines, and the folder and the number stay on its last line, inside the header", $"{whole} {end} {Box(host)}");
        var shown = reader.Actions.Children.OfType<Button>().Where(b => b.IsVisible).ToList();
        suite.Check(World.ById<Button>(reader, "Reader.More").TranslatePoint(new(Metric.IconButton, 0), reader).X <= reader.ActualWidth && shown.Count == 4 && !shown.Any(b => Box(b).IntersectsWith(Box(host))), "and at 960 wide the title never runs under the buttons");
        {
            // A pane too narrow for the title and the buttons side by side gives the title the whole line.
            var (name, mail, reply) = (Text("Reader.From"), Text("Reader.Address"), World.ById<Button>(reader, "Reader.Reply")); double Middle(FrameworkElement e) => Box(e).Top + Box(e).Height / 2;
            suite.Check(reader.Narrow && !reader.Folded && Math.Abs(Box(host).Right - (reader.ActualWidth - Metric.ReaderSide)) < 1 && Box(reply).Top >= Box(host).Bottom && Math.Abs(Middle(reply) - Middle(name)) < 2 && Y(Text("Reader.Date")) >= Box(name).Bottom - 1 && Y(Text("Reader.Date")) < Y(List("Reader.To")),
                "in a pane too narrow for both, the title has the whole width, the buttons stand on the sender's line and the date under the name", $"title {Box(host)}, reply {Box(reply)}, name {Box(name)}, pane {reader.ActualWidth:0}");
            string said = reader.HeaderSubject; int cut = said.IndexOf('\u2026');
            suite.Check(cut > 0 && cut < ReaderMail.Long.Length && ReaderMail.Long.StartsWith(said[..cut], StringComparison.Ordinal) && ReaderMail.Long[cut] == ' ' && said[cut - 1] != ' ', "a title too long for three lines is cut after a whole word, never inside one", said);
            double Natural(TextBlock t) { var probe = new TextBlock { Text = t.Text, FontSize = t.FontSize, FontWeight = t.FontWeight, FontFamily = t.FontFamily }; probe.Measure(new(double.PositiveInfinity, double.PositiveInfinity)); return probe.DesiredSize.Width; }
            await w.ReadAsync(Many); await World.SettleAsync(250);
            var line = World.ById<HeadLine>(reader, "Reader.Sender"); double left = line.ActualWidth - name.ActualWidth - reader.Actions.ActualWidth;
            suite.Check(name.Text == "Dana Whitfield" && name.ActualWidth >= Natural(name) - .5 && mail.Text == Mail.Dana && (mail.IsVisible ? mail.ActualWidth >= Math.Min(Natural(mail), HeadLine.LeastAside) - .5 : left < HeadLine.LeastAside + Space.X2) && (name.ToolTip as string ?? "").Contains(Mail.Dana, StringComparison.Ordinal),
                "the sender's name is whole, and the address beside it is readable or left to the tool tip, never a fragment", $"name {name.ActualWidth:0.#} of {Natural(name):0.#}, address {(mail.IsVisible ? mail.ActualWidth : 0):0.#} of {Natural(mail):0.#}, room {left:0.#}");
            // The address gives way in whole steps as the pane narrows: readable, or gone.
            var seen = new List<string>();
            foreach (double width in new[] { 1100d, 1060, 1020, 990, 960 }) { main.Width = width; await World.SettleAsync(200); if (mail.IsVisible && mail.ActualWidth < Math.Min(Natural(mail), HeadLine.LeastAside) - .5) seen.Add($"{width:0}: {mail.ActualWidth:0.#}"); if (name.ActualWidth < Natural(name) - .5) seen.Add($"{width:0}: name {name.ActualWidth:0.#}"); }
            suite.Check(seen.Count == 0, "at no width on the way does the address shrink to a few letters or the name lose a letter to it", string.Join(", ", seen));
            await w.ReadAsync(ReaderMail.Long); await World.SettleAsync(200);
        }
        await w.LooksAsync(main, suite, "reader-960");
        await main.OpenAsync(main.Row(h => h.Subject.Contains("Northline Studio", StringComparison.Ordinal) && h.Subject.Contains('ا'), "the Arabic title")); await World.UntilAsync(() => reader.Linked, "the link of the Arabic title"); await World.SettleAsync(200);
        suite.Check(title.FlowDirection == FlowDirection.RightToLeft && pieces[0].Text == "Northline Studio" && pieces[3].Text == Icons.ChevronLeft && Box(pieces[1]).Left < Box(pieces[0]).Left, "a right-to-left title keeps its last words together and has the folder and the number at its left end", pieces[0].Text);
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "reader-link-rtl-light.png"));
        {
            static string Drawn(string text) { var b = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.RightToLeft, new Typeface(Correspo.Shell.Type.Text, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 40, Brushes.Black, 1).BuildGeometry(new()).Bounds; return $"{b.Width:0.0} x {b.Height:0.0}"; }
            string heh = ReaderView.Initials("هدى الصراف");
            suite.Check(heh.StartsWith('ه') && heh.Count(char.IsLetter) == 1 && Drawn(heh) != Drawn("ه") &&ReaderView.Initials("Jonas Weber") == "JW",
                "the single letter of an Arabic name keeps the shape it has at the start of the name, so a heh is not a small ring that reads like a five", $"{Drawn(heh)} alone {Drawn("ه")}");
        }
        main.Width = 1440; await World.SettleAsync(200);

        // ---- Bars ----
        await w.ReadAsync(Proofs); await w.Desk.SetFlagAsync([reader.Row!], new(FlagState.Flagged)); await World.UntilAsync(() => main.Bar("Mark complete") != null, "the follow-up bar"); await World.SettleAsync(200);
        var done = main.Bar("Mark complete")!; var words = World.All<TextBlock>(done).Single();
        suite.Check(done.ActualHeight >= Metric.IconButton && done.ActualWidth >= 100 && words.FontSize >= Correspo.Shell.Type.Secondary && done.Background is SolidColorBrush { Color.A: 255 } && ReferenceEquals(done.Style, Application.Current.FindResource("Action")) && AutomationProperties.GetName(done) == "Mark complete",
            "Mark complete is a real button of normal size with a surface of its own", $"{done.ActualWidth} x {done.ActualHeight}");
        double edge = X(World.ById<TextBlock>(reader, "Reader.Subject"));
        suite.Check(reader.Bars.Children.Count > 0 && reader.Bars.Children.OfType<FrameworkElement>().All(b => Math.Abs(X(b) - edge) < .5 && Math.Abs(b.Margin.Right - Metric.ReaderSide) < .5 && b.ActualHeight >= Metric.IconButton + 2 * Space.X2), "every bar starts where the subject starts and has room around its text", string.Join(",", reader.Bars.Children.OfType<FrameworkElement>().Select(b => X(b))));
        var sign = World.All<FlagSign>(reader.Bars.Children.OfType<Border>().First(b => World.All<Button>(b).Contains(done))).First(); TextBlock Part(FlagSign of, string glyph) => of.Children.OfType<TextBlock>().First(t => t.Text == glyph);
        suite.Check(sign.Shape == FlagShape.Filled && ReferenceEquals(Part(sign, Icons.FlagFilled).Foreground, Application.Current.Resources["Flag"]) && ReferenceEquals(Part(sign, Icons.FlagFilled).Foreground, Part(World.All<FlagSign>(main.CommandButton(MailCommand.Flag)).First(), Icons.Flag).Foreground),
            "the flag of the follow-up bar is the red flag of the command bar and the rows, not an accent-coloured one");
        await w.LooksAsync(main, suite, "reader-bars");
        var flagged = reader.Row!.Key; World.Click(main.Bar("Mark complete")!); await World.UntilAsync(() => main.Bar("Mark complete") == null, "completion");
        suite.Check(reader.Row?.Key == flagged && reader.Row.Header.Flag.State == FlagState.Complete, "and it completes the follow-up of the open email", reader.Row?.Header.Flag.State.ToString());

        // ---- Large text ----
        await w.ReadAsync(Many); FrameWindow.ForcedTextScale = 1.5; main.Rescale(); main.Width = 1440; await World.SettleAsync(400);
        suite.Check(Y(List("Reader.Cc")) >= Y(List("Reader.To")) + List("Reader.To").ActualHeight && reader.Actions.Children.OfType<Button>().All(b => b.TranslatePoint(new(b.ActualWidth, 0), reader).X <= reader.ActualWidth + .5) && Regex.IsMatch(List("Reader.To").Text, @" \+\d+$"), "with large text the lines still stand apart and every header button is inside the pane", List("Reader.To").Text);
        await w.LooksAsync(main, suite, "reader-large-text");
        {
            // The smallest window at 150% text leaves the reader about 250 wide. The header still says who wrote and what about.
            main.Width = 720; main.Height = 700; await World.SettleAsync(500);
            var (name, date, reply, all, forward, last) = (Text("Reader.From"), Text("Reader.Date"), World.ById<Button>(reader, "Reader.Reply"), World.ById<Button>(reader, "Reader.ReplyAll"), World.ById<Button>(reader, "Reader.Forward"), World.ById<Button>(reader, "Reader.More"));
            var offered = Commands.Menu(main, [reader.Row!]).OfType<MenuItem>().Select(i => AutomationProperties.GetAutomationId(i)).ToList();
            suite.Check(reader.Narrow && reader.Folded && reply.IsVisible && last.IsVisible && !all.IsVisible && !forward.IsVisible && offered.Contains("Menu.ReplyAll") && offered.Contains("Menu.Forward") && last.TranslatePoint(new(Metric.IconButton, 0), reader).X <= reader.ActualWidth + .5,
                "in the narrowest pane with large text Reply and More stay on the sender's line, and Reply All and Forward are in More", $"pane {reader.ActualWidth:0}");
            suite.Check(host.ActualWidth >= reader.ActualWidth - 2 * Metric.ReaderSide - 1 && title.ActualHeight <= 3 * 28 + 1 && name.ActualWidth >= 60 && !name.Text.Contains('@') && When.Forms(reader.Row!.Header.Date).Contains(date.Text) && date.IsVisible && date.ActualWidth > 40 && date.TranslatePoint(new(date.ActualWidth, 0), reader).X <= reader.ActualWidth - Metric.ReaderSide + .5,
                "and there the title has the whole width, the name keeps room to be read and the date is whole in one of its shorter forms", $"title {host.ActualWidth:0} of {reader.ActualWidth:0}, name {name.ActualWidth:0}, date '{date.Text}' {date.ActualWidth:0}");
            await w.LooksAsync(main, suite, "reader-narrow-large-text");
            main.Width = 1440; main.Height = 900; await World.SettleAsync(200);
        }
        FrameWindow.ForcedTextScale = null; main.Rescale(); await World.SettleAsync(200);

        // ---- The separate window ----
        await w.ReadAsync(Proofs); var window = MessageWindow.Open(w.Desk, reader.Row!); var other = window.Reader;
        await World.UntilAsync(() => other.Body.Shown == other.Row?.Key && other.Row != null && other.Linked, "the message window"); await World.SettleAsync(300);
        suite.Check(other.Linked && AutomationProperties.GetName(other.Count) == "Show all 3 emails in this subject" && World.ById<ReadText>(other, "Reader.To").IsVisible && other.Actions.Children.OfType<Button>().All(b => ReferenceEquals(b.Style, icon)) && ReferenceEquals(other.Expand.Style, Application.Current.FindResource("Reveal")),
            "the separate message window has the same header: the link, the recipient lines that open, and the icon buttons");
        await w.LooksAsync(window, suite, "reader-window");
        World.Click(other.Count); await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Subject && main.Rows.Count == 3, "the subject from the window");
        suite.Check(main.Rows.All(r => r.Header.Subject == Proofs) && window.IsLoaded && other.Linked, "its link shows the subject in the main window and stays a link, because that window has no list");
        window.Close(); await World.SettleAsync(200);
        suite.Equal(0, World.Unhandled.Count, "nothing failed unseen while the header was used");
    }
}

/// <summary>A dark theme shows a dark email, the way Outlook does, and everything that leaves the reader still has the colours it was sent in.</summary>
sealed class ReaderDarkChecks : IChecks
{
    public string Area => "Reader in the dark";
    public int Minimum => 37;
    public int Order => 22;
    public TimeSpan Limit => TimeSpan.FromMinutes(5);

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "dark", prefs: p => p.Theme = "Dark"); var main = w.Main; var reader = main.Reader; var body = reader.Body;
        await ReaderMail.DeliverAsync(w);
        string paper = ReaderMail.Rgb("Paper"); string Pane() => ReaderMail.Rgb(reader.Ground); const string white = "rgb(255, 255, 255)";
        // The switch is an entry of the reader's three dots.
        MenuItem? Sun() => reader.Menu(reader.Row!).OfType<MenuItem>().FirstOrDefault(i => AutomationProperties.GetAutomationId(i) == "Reader.Menu.Colours"); string Offer() => Sun()?.Header as string ?? "";
        async Task ShownAsync(bool dark) { await World.UntilAsync(() => reader.ShownDark == dark, dark ? "dark" : "original"); var limit = DateTime.UtcNow.AddSeconds(12 * Suite.Patience); while (ReaderMail.IsDark(await body.PaperAsync()) != dark) { if (DateTime.UtcNow > limit) throw new TimeoutException($"the page did not turn {(dark ? "dark" : "white")}: it is {await body.PaperAsync()}, shown {body.Shown}, row {reader.Row?.Key}"); await Task.Delay(30); } }

        // ---- Six emails built in six ways ----
        suite.Check(ReaderMail.IsDark(paper) && w.Desk.Pref.DarkMessages, "a dark theme shows emails with a dark background unless the preference is turned off", paper);
        int n = 0;
        foreach (var subject in ReaderMail.Six)
        {
            n++; await w.ReadAsync(subject); await World.SettleAsync(250);
            var (worst, texts) = await body.ContrastAsync(); string page = await body.PaperAsync();
            suite.Check((subject == ReaderMail.Letter ? ReaderMail.IsDark(page) : page == Pane()) && body.Surround == Palette.Of(reader.Ground) && ((SolidColorBrush)main.ReadPane.Background).Color == body.Surround && texts > 0 && worst >= 4.5, $"dark reading {n}: {What(subject)} is on the theme's dark page and every text in it has 4.5 to 1 or better", $"{page} on {body.Surround}, wanted {Pane()}, worst {worst:N3} of {texts} texts");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, $"reader-dark-{n}.png"));
            World.Click(Sun()!); await ShownAsync(false); await World.SettleAsync(200); await World.ShotAsync(main, Path.Combine(suite.Evidence, $"reader-original-{n}.png"));
        }
        static string What(string subject) => subject == ReaderMail.Plain ? "plain text" : subject == ReaderMail.Simple ? "simple formatted mail" : subject == ReaderMail.Letter ? "a newsletter built of tables" : subject == ReaderMail.Card ? "mail with white set inline" : subject == ReaderMail.Chain ? "a quoted chain with coloured rules" : "right-to-left mail";

        // ---- What stays recognisable ----
        await w.ReadAsync(ReaderMail.Letter); await World.SettleAsync(200);
        string banner = await body.PageAsync("getComputedStyle(document.querySelector('td')).backgroundColor"), cell = await body.PageAsync("getComputedStyle(document.querySelector('table table td[bgcolor]')).backgroundColor"), outer = await body.PageAsync("getComputedStyle(document.querySelector('div')).backgroundColor");
        suite.Check(banner == "rgb(11, 83, 148)" && ReaderMail.IsDark(cell) && cell != paper && ReaderMail.IsDark(outer), "the newsletter keeps its blue banner, and its white and pale panels are dark panels now", $"{banner} {cell} {outer}");
        await w.ReadAsync(ReaderMail.Chain); await World.SettleAsync(200);
        string rules = await body.PageAsync("[...document.querySelectorAll('blockquote')].map(b => getComputedStyle(b).borderLeftColor).join('|')"); var hues = rules.Split('|').Select(r => Regex.Matches(r, @"\d+").Select(m => int.Parse(m.Value)).ToArray()).ToList();
        suite.Check(hues.Count == 2 && hues[0][2] > hues[0][0] + 40 && hues[1][0] > hues[1][2] + 40, "the rules beside the quotes are still blue and orange", rules);
        await w.ReadAsync(ReaderMail.Arabic); await World.SettleAsync(200);
        suite.Check(await body.PageAsync("getComputedStyle(document.querySelector('div')).direction") == "rtl" && (await body.VisibleTextAsync()).Contains("الموعد النهائي", StringComparison.Ordinal), "right-to-left mail still reads from the right");

        // ---- Pictures ----
        await w.ReadAsync(ReaderMail.Card); await World.SettleAsync(200);
        async Task<string> PlatesAsync() => await body.PageAsync("[...document.images].map(e => getComputedStyle(e).backgroundColor + ' ' + e.naturalWidth + 'x' + e.naturalHeight).join('|')");
        string plate = $"rgb({Convert.ToInt32(MailReaderView.Plate[1..3], 16)}, {Convert.ToInt32(MailReaderView.Plate[3..5], 16)}, {Convert.ToInt32(MailReaderView.Plate[5..7], 16)})";
        var until = DateTime.UtcNow.AddSeconds(8 * Suite.Patience); string plates = await PlatesAsync(); while (!plates.StartsWith(plate, StringComparison.Ordinal) && DateTime.UtcNow < until) { await Task.Delay(50); plates = await PlatesAsync(); }
        suite.Equal($"{plate} 168x48|rgba(0, 0, 0, 0) 168x48|rgba(0, 0, 0, 0) 168x48", plates, "a dark logo without paper gets a light plate behind it, a light logo and a picture with its own paper get none, and all three are shown as they were sent");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "reader-dark-logo.png"));
        var dark = ReaderMail.Drawing(Color.FromRgb(0x1B, 0x1B, 0x1B), null); var page0 = ((SolidColorBrush)Application.Current.Resources["Paper"]).Color;
        suite.Check(MessagePictures.Sinks(dark, page0) && !MessagePictures.Sinks(ReaderMail.Drawing(Color.FromRgb(0xF5, 0xF5, 0xF5), null), page0) && !MessagePictures.Sinks(ReaderMail.Drawing(Color.FromRgb(0x1B, 0x1B, 0x1B), Colors.White), page0) && !MessagePictures.Sinks(Samples.Pixel, page0) && !MessagePictures.Sinks([.. dark.Take(60)], page0) && !MessagePictures.Sinks(Samples.Noise(4000, 7), page0) && !MessagePictures.Sinks(dark, Colors.White),
            "only a dark drawing on nothing counts as lost on a dark page; a spacer, a broken file and noise are left alone");
        World.Click(Sun()!); await ShownAsync(false); await World.SettleAsync(300);
        suite.Check((await PlatesAsync()).StartsWith("rgba(0, 0, 0, 0) ", StringComparison.Ordinal), "in original colours the logo stands on the sender's white, without a plate", await PlatesAsync());

        // ---- Sun and moon ----
        await w.ReadAsync(ReaderMail.Simple); await World.SettleAsync(200);
        suite.Check(Offer() == "Show original colours" && Sun()!.Icon is TextBlock { Text: Icons.Sun } && reader.ShownDark && !World.All<Button>(reader).Any(b => AutomationProperties.GetAutomationId(b) == "Reader.Colours"),
            "in a dark theme the three dots offer the original colours, with a sun, and the header has no button of its own for it");
        World.Click(Sun()!); await ShownAsync(false);
        suite.Check(await body.PaperAsync() == white && await body.PageAsync("getComputedStyle(document.querySelector('p')).color") == "rgb(31, 73, 125)" && Offer() == "Show with a dark background" && Sun()!.Icon is TextBlock { Text: Icons.Moon }, "the sun shows the open email on white in the colours it was sent in, and turns into a moon");
        await w.Desk.SetFlagAsync([reader.Row!], new(FlagState.Flagged)); await World.UntilAsync(() => main.Bar("Mark complete") != null, "the flag"); reader.Restyle(); await World.SettleAsync(400);
        suite.Check(!reader.ShownDark && await body.PaperAsync() == white, "that is remembered while the email stays open, also when it is flagged meanwhile");
        // No moment of the change to the next email may show a white pane.
        var seen = new List<Color>(); var next = await w.FindAsync(ReaderMail.Chain); main.List.SelectedItem = next;
        while (!(reader.Row?.Key == next.Key && body.Shown == next.Key)) { if (reader.Row?.Key == next.Key || body.Shown == null) seen.Add(body.Surround); await Task.Delay(5); }
        seen.Add(body.Surround);
        suite.Check(seen.Count > 0 && seen.All(c => c == Palette.Of(reader.Ground)) && reader.ShownDark && await body.PaperAsync() == Pane() && Offer() == "Show original colours", "the next email starts dark again, and the pane behind it is dark from the first moment", string.Join(" ", seen.Distinct()));
        await w.ReadAsync(ReaderMail.Simple); await World.SettleAsync(200);
        suite.Check(reader.ShownDark && await body.PaperAsync() == Pane(), "and so does the first one when it is opened again");
        World.Click(Sun()!); await ShownAsync(false); World.Click(Sun()!); await ShownAsync(true);
        suite.Check(await body.PaperAsync() == Pane() && (await body.ContrastAsync()).Worst >= 4.5, "the moon brings the dark page back");
        // The page moves with its pane, white parts of the message included, and its text stays readable on every shade the pane takes.
        var shades = new List<string>();
        foreach (var (name, take) in new (string, Action)[] { ("under the pointer", () => main.Shades.Point(main.ReadPane)), ("in use", () => main.Shades.Use(main.ReadPane)), ("at rest", () => { main.Shades.Point(null); main.Shades.Use(main.ListPane); }) })
        {
            take(); await World.SettleAsync(120); string now = await body.PaperAsync(); double least = (await body.ContrastAsync()).Worst; int apart = int.Parse(await body.PageAsync("[...document.querySelectorAll('[data-ground]')].filter(e => getComputedStyle(e).backgroundColor !== getComputedStyle(document.body).backgroundColor).length"), System.Globalization.CultureInfo.InvariantCulture);
            shades.Add($"{name} {now} {(now == Pane() && ((SolidColorBrush)main.ReadPane.Background).Color == body.Surround && least >= 4.5 && apart == 0 ? "right" : $"wrong: pane {Pane()}, worst {least:0.00}, {apart} parts apart")}");
        }
        suite.Check(shades.All(s => s.EndsWith("right", StringComparison.Ordinal)) && shades.Select(s => s.Split(" rgb")[1]).Distinct().Count() == 3, "the email takes the shade of its pane under the pointer, in use and at rest, and stays readable on each", string.Join("; ", shades));
        suite.Check(World.All<MenuItem>(main).All(i => i.Header as string != "Adapt messages to the dark theme") && Commands.Menu(main, [reader.Row!]).OfType<MenuItem>().All(i => !(i.Header as string ?? "").Contains("dark", StringComparison.OrdinalIgnoreCase)), "the reader's own menu is the one place for it: the menu of the list doesn't repeat the choice");

        // ---- What leaves the reader has the colours it was sent in ----
        var row = reader.Row!; var content = reader.Content!; string shownDark = w.Desk.Work.Formats.Render(content, ReaderView.Shown(true)).Html;
        static HashSet<string> Colours(string html) => [.. Regex.Matches(html, "#[0-9A-Fa-f]{6}").Select(m => m.Value.ToUpperInvariant())];
        var darkOnly = Colours(shownDark); darkOnly.ExceptWith(Colours(w.Desk.Work.Formats.Render(content, new RenderOptions()).Html));
        bool Original(string? html) => html != null && ReaderMail.Written.All(c => html.Contains(c, StringComparison.OrdinalIgnoreCase)) && !Colours(html).Overlaps(darkOnly) && !html.Contains("data-on-dark", StringComparison.Ordinal);
        suite.Check(darkOnly.Count >= 4 && !ReaderMail.Written.Any(c => shownDark.Contains(c, StringComparison.OrdinalIgnoreCase)) && reader.ShownDark, "on screen the dark page really uses other colours than the sender wrote", string.Join(" ", darkOnly));
        foreach (var (id, subject, what) in new[] { ("Reader.Reply", "RE: " + ReaderMail.Simple, "a reply"), ("Reader.Forward", "FW: " + ReaderMail.Simple, "a forward") })
        {
            await w.ReadAsync(ReaderMail.Simple); var last = main.Compose; World.Click(World.ById<Button>(reader, id)); var compose = await main.ComposerAsync(last);
            if (id == "Reader.Forward") compose.To.Add([new("", Mail.Dana)]);
            string editing = await compose.Editor.HtmlAsync(); World.Click(compose.SendButton);
            await World.UntilAsync(() => w.Received(Mail.Dana, subject).Count > 0, "delivery of " + what, 20);
            string? delivered = w.Received(Mail.Dana, subject).Last().Mime.HtmlBody;
            suite.Check(Original(delivered) && Original(editing), $"{what} written in the dark theme delivers the quoted email in its original colours, with none of the dark ones", delivered);
            await World.UntilAsync(() => main.Compose == null || main.Compose != compose, "the draft to close"); await World.SettleAsync(200);
        }
        await w.ReadAsync(ReaderMail.Simple); row = reader.Row!;
        var saved = Mail.Parse(await w.Desk.ExportAsync(row, default));
        suite.Check(Original(saved.HtmlBody) && saved.Subject == ReaderMail.Simple, "saving the email from the dark theme writes the file in its original colours", saved.HtmlBody);
        await Commands.RunAsync(main, MailCommand.Print, [row]); await World.UntilAsync(() => Application.Current.Windows.OfType<PrintWindow>().Any(p => p.View.Shown != null), "the print preview", 20);
        var print = Application.Current.Windows.OfType<PrintWindow>().Single(); await World.SettleAsync(200);
        suite.Check(await print.View.PaperAsync() == white && print.View.Surround == Colors.White && await print.View.PageAsync("getComputedStyle([...document.querySelectorAll('p')].find(p => p.textContent.startsWith('Dear'))).color") == "rgb(31, 73, 125)" && await print.View.PageAsync("document.querySelectorAll('[data-on-dark]').length") == "0",
            "printing from the dark theme prints the email on white in its original colours", await print.View.PaperAsync());
        await World.ShotAsync(print, Path.Combine(suite.Evidence, "reader-print-from-dark.png")); print.Close(); await World.SettleAsync(200);

        // ---- The preference, and the light theme ----
        w.Desk.Pref.DarkMessages = false; w.Desk.Restyle(); await ShownAsync(false);
        suite.Check(await body.PaperAsync() == white && Offer() == "Show with a dark background", "with the preference off a dark theme shows emails as they were sent, and the moon offers the dark page for this one");
        World.Click(Sun()!); await ShownAsync(true); suite.Check(await body.PaperAsync() == Pane(), "which it then shows");
        await w.ReadAsync(ReaderMail.Letter); await World.SettleAsync(200); suite.Check(!reader.ShownDark && await body.PaperAsync() == "rgb(244, 244, 244)", "and the next email is as it was sent again, as the preference says", await body.PaperAsync());
        w.Desk.Pref.DarkMessages = true; w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await ShownAsync(false); await World.SettleAsync(200);
        suite.Check(Sun() == null && await body.PaperAsync() == "rgb(244, 244, 244)" && body.Surround == Palette.Of(reader.Ground) && (await body.ContrastAsync()).Texts > 0 && await body.PageAsync("getComputedStyle(document.querySelector('td')).backgroundColor") == "rgb(11, 83, 148)" && await body.PageAsync("document.querySelectorAll('[data-on-dark]').length") == "0",
            "a light theme offers no such choice and shows every email exactly as it was sent");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "reader-letter-light.png"));
        w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await ShownAsync(true); main.Width = 960; await World.SettleAsync(400);
        suite.Check(ReaderMail.IsDark(await body.PaperAsync()) && (await body.ContrastAsync()).Worst >= 4.5 && Offer() == "Show original colours", "back in the dark theme and at 960 wide the newsletter is dark again and so is the offer");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "reader-dark-960.png"));

        // ---- An email opened from a file or from another email is read the same way ----
        string file = Path.Combine(w.Profile, "attached-in-the-dark.eml"); Reading.Letter(Mail.Dana, "Attached in the dark", new TextPart("html") { Text = ReaderMail.SimpleHtml }).WriteTo(file);
        await new AttachedMessage(w.Desk, main).OpenAsync(file); var preview = await Reading.PreviewAsync(); var inner = World.All<MailReaderView>(preview).Single(); await World.SettleAsync(300);
        async Task TurnsAsync(bool dark) { var limit = DateTime.UtcNow.AddSeconds(12 * Suite.Patience); while (ReaderMail.IsDark(await inner.PaperAsync()) != dark) { if (DateTime.UtcNow > limit) throw new TimeoutException($"the attached email did not turn {(dark ? "dark" : "white")}: {await inner.PaperAsync()}"); await Task.Delay(30); } }
        var turn = World.ById<Button>(preview, "Attached.Colours");
        suite.Check(await inner.PaperAsync() == paper && turn.IsVisible && AutomationProperties.GetName(turn) == "Show original colours" && ((TextBlock)turn.Content).Text == Icons.Sun && ReferenceEquals(turn.Style, Application.Current.FindResource("Icon")) && turn.ActualWidth == Metric.IconButton,
            "an email opened from a file is dark in a dark theme and has the reader's sun button", await inner.PaperAsync());
        await World.ShotAsync(preview, Path.Combine(suite.Evidence, "attached-dark.png"));
        World.Click(turn); await TurnsAsync(false);
        suite.Check(await inner.PaperAsync() == white && await inner.PageAsync("getComputedStyle(document.querySelector('p')).color") == "rgb(31, 73, 125)" && AutomationProperties.GetName(turn) == "Show with a dark background" && ((TextBlock)turn.Content).Text == Icons.Moon && inner.Surround == Colors.White,
            "its sun shows that email on white in the colours it was sent in, and turns into a moon", await inner.PaperAsync());
        await World.ShotAsync(preview, Path.Combine(suite.Evidence, "attached-original.png"));
        World.Click(turn); await TurnsAsync(true);
        suite.Check(await inner.PaperAsync() == paper && (await inner.ContrastAsync()).Worst >= 4.5, "and its moon brings the dark page back", await inner.PaperAsync());
        w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await TurnsAsync(false); await World.SettleAsync(200);
        suite.Check(await inner.PaperAsync() == white && !turn.IsVisible && inner.Surround == Colors.White, "a change to the light theme while it is open redraws it as it was sent, and the button goes", await inner.PaperAsync());
        w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await TurnsAsync(true); await World.SettleAsync(200);
        suite.Check(await inner.PaperAsync() == paper && turn.IsVisible && AutomationProperties.GetName(turn) == "Show original colours" && inner.Surround == ((SolidColorBrush)Application.Current.Resources["Paper"]).Color, "and back in the dark theme it is dark again without being opened again", await inner.PaperAsync());
        w.Desk.Pref.DarkMessages = false; w.Desk.Restyle(); await TurnsAsync(false);
        suite.Check(await inner.PaperAsync() == white && turn.IsVisible && AutomationProperties.GetName(turn) == "Show with a dark background", "the preference turned off while it is open shows it as sent, and the moon offers the dark page", await inner.PaperAsync());
        w.Desk.Pref.DarkMessages = true; w.Desk.Restyle(); await TurnsAsync(true); preview.Close(); await World.SettleAsync(200);
        suite.Equal(0, World.Unhandled.Count, "nothing failed unseen while emails were shown dark");
    }
}
