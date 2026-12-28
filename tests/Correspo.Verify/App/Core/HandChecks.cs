using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Correspo.Shell;
using Correspo.Surface;
using MimeKit;

namespace Correspo.Verify;

/// <summary>What the hand does while writing: names that are chosen and carried from line to line, files that are opened or taken off, lists with another bullet, and drafts that are thrown away.</summary>
sealed class HandChecks : IChecks
{
    public string Area => "Names, files and drafts by hand";
    public int Minimum => 20;
    public int Order => 25;

    static MailAddress P(string name, string address) => new(name, address);
    static string Who(RecipientBox b) => string.Join(",", b.People.Select(p => p.Name));
    static string Chosen(RecipientBox b) => string.Join(",", b.Marked.Select(p => p.Name));
    static List<Button> Chips(RecipientBox b) => World.All<NamePanel>(b).First().Children.OfType<Button>().Where(c => c.IsVisible).ToList();

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "by-hand", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync();
        var v = await main.WriteAsync("By hand"); v.To.Set([], "");
        MailAddress[] four = [P("Dana", Mail.Dana), P("Marcus", Mail.Marcus), P("Leen", Mail.Leen), P("Tom", Mail.Tom)];

        // ---- Names ----
        v.To.Add(four); await World.SettleAsync(200); var chips = Chips(v.To); suite.Equal(4, chips.Count, "four names stand on the To line");
        v.To.Pick(four[1..3]); suite.Equal("Marcus,Leen", Chosen(v.To), "several names can be chosen together");
        suite.Check(chips.Select(c => ((SolidColorBrush)c.Background).Color).Distinct().Count() == 2 && Palette.Of("Chosen") is { } grey && Math.Abs(grey.R - grey.B) <= 6, "and show it in a neutral grey, darker than the others");
        v.To.Land(new(v.To, four[2..3]), 0); suite.Equal("Leen,Dana,Marcus,Tom", Who(v.To), "a name carried within the line goes where it was let go");
        v.Cc.Land(new(v.To, [four[0], four[1]]), 0); await World.SettleAsync(100);
        suite.Equal("Leen,Tom|Dana,Marcus|Dana,Marcus", $"{Who(v.To)}|{Who(v.Cc)}|{Chosen(v.Cc)}", "two names carried from To to Cc leave To, arrive in Cc in their order, and stay chosen there");
        suite.Check(v.To.History.Undo() && Who(v.To) == "Leen,Dana,Marcus,Tom" && Who(v.Cc) == "", "one Ctrl+Z puts both back", $"{Who(v.To)}|{Who(v.Cc)}");
        v.Cc.Land($"Jonas <{Mail.Jonas}>", null); suite.Check(v.Cc.People.Count == 1 && v.Cc.People[0].Same(Mail.Jonas), "an address dragged in as words becomes a name", string.Join(";", v.Cc.People));
        // The whole header takes a dragged name, not only the thin line itself.
        var header = World.ById<Border>(v, "Compose.Header"); double gap = v.Cc.TranslatePoint(new(), v).Y - v.To.TranslatePoint(new(0, v.To.ActualHeight), v).Y;
        suite.Check(header.AllowDrop && gap < 1 && v.To.ActualHeight >= 40, "the header takes a dragged name anywhere, and the lines meet without a gap that would not", $"gap {gap:0.#}, line {v.To.ActualHeight:0.#}");
        // At() is what decides between which names it lands.
        await World.SettleAsync(150); var row = Chips(v.To); var panel = UI.Ancestor<NamePanel>(row[0])!; Point Mid(Button b, double part) => b.TranslatePoint(new(b.ActualWidth * part, b.ActualHeight / 2), panel);
        suite.Equal("0 1 1 4", string.Join(" ", v.To.At(Mid(row[0], .2)), v.To.At(Mid(row[0], .8)), v.To.At(Mid(row[1], .2)), v.To.At(new(5000, 5))), "the half of a name the pointer is over decides on which side of it they land");

        // ---- Bullets ----
        await v.Editor.TypeAsync("Paper samples"); await Writing.MenuAsync(World.ById<Button>(v, "Format.BulletStyle"), "Square", World.ById<Button>(v, "Format.Bullets")); await World.SettleAsync(250);
        suite.Check(v.Editor.State is { Bullets: true, BulletStyle: "square" }, "the arrow beside Bullets offers other bullets, and Square makes a list of them", $"{v.Editor.State.Bullets} {v.Editor.State.BulletStyle}");
        await Writing.MenuAsync(World.ById<Button>(v, "Format.BulletStyle"), "Hollow", World.ById<Button>(v, "Format.Bullets")); await World.SettleAsync(250);
        suite.Equal("circle", v.Editor.State.BulletStyle, "a list that is there changes its bullet");
        await Writing.MenuAsync(World.ById<Button>(v, "Format.NumberStyle"), "a.  b.  c.", World.ById<Button>(v, "Format.Numbering")); await World.SettleAsync(250);
        suite.Check(v.Editor.State is { Numbering: true, BulletStyle: "lower-alpha" }, "and the arrow beside Numbering makes it a list with letters", v.Editor.State.BulletStyle);

        // ---- Files ----
        string folder = suite.Folder("by-hand-files"); var files = new[] { "One.txt", "Two.txt", "Three.txt" }.Select(n => { var p = Path.Combine(folder, n); File.WriteAllText(p, n); return p; }).ToList();
        await v.AttachAsync(files); await World.UntilAsync(() => v.Files.Items.Count == 3, "three files"); await World.SettleAsync(150);
        var opened = new List<string>(); AttachmentStrip.Launched = p => opened.Add(Path.GetFileName(p));
        try
        {
            List<Button> Files() => World.All<Button>(v.Files).Where(b => AutomationProperties.GetAutomationId(b) == "Attachment").ToList();
            static MouseButtonEventArgs Mouse1(RoutedEvent e) => new(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = e };
            void Down(UIElement at) => at.RaiseEvent(Mouse1(UIElement.PreviewMouseLeftButtonDownEvent));
            var one = Files()[0]; var cross = World.All<Button>(one).First(b => AutomationProperties.GetAutomationId(b) == "Attachment.Remove");
            Down(cross); World.Click(cross); await World.SettleAsync(150); suite.Check(opened.Count == 0 && string.Join(",", v.Files.Items.Select(i => i.Name)) == "Two.txt,Three.txt", "the cross of a file takes it off and opens nothing", $"{string.Join(",", opened)}|{string.Join(",", v.Files.Items.Select(i => i.Name))}");
            // The second press of a hasty hand lands on the file that moved up.
            Files()[0].RaiseEvent(Mouse1(Control.MouseDoubleClickEvent)); await World.SettleAsync(150); suite.Equal(0, opened.Count, "neither does the second press of a hasty hand, on the file that moved into its place");
            var two = Files()[0]; Down(two); World.Click(two); await World.SettleAsync(200); suite.Equal(0, opened.Count, "one click on a file only chooses it");
            Down(two); two.RaiseEvent(Mouse1(Control.MouseDoubleClickEvent)); await World.UntilAsync(() => opened.Count > 0, "the file"); suite.Check(opened.SequenceEqual(["Two.txt"]), "a double click opens it, once", string.Join(",", opened));
        }
        finally { AttachmentStrip.Launched = null; }

        // ---- Drafts ----
        await w.Desk.DiscardAsync(v.Id); await World.UntilAsync(() => main.Compose == null, "the draft to go");
        async Task<Guid> Leave(string subject) { var c = await main.WriteAsync(subject); await c.SaveAsync(); var id = c.Id; await main.CloseDraftAsync(main.Drafts.First(d => d.Id == id)); await World.SettleAsync(120); return id; }
        await Leave("Draft one"); await Leave("Draft two"); await Leave("Draft three");
        await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.UntilAsync(() => main.Rows.Count(r => r.Header.Subject.StartsWith("Draft ", StringComparison.Ordinal)) == 3, "the three drafts"); await World.SettleAsync(200);
        MessageItem D(string subject) => main.Rows.First(r => r.Header.Subject == subject);
        main.List.SelectedItem = D("Draft two"); await World.UntilAsync(() => main.Compose is { Ready: true } c && c.SubjectBox.Text == "Draft two", "the second draft", 20); await World.SettleAsync(200);
        World.Click(World.ById<Button>(main.Compose!, "Compose.Discard")); await World.UntilAsync(() => main.Rows.All(r => r.Header.Subject != "Draft two"), "the draft to leave the list");
        await World.UntilAsync(() => main.Compose is { Ready: true } c && c.SubjectBox.Text.StartsWith("Draft ", StringComparison.Ordinal), "the next draft", 20);
        suite.Check(main.Place.Scope.Kind == ScopeKind.Drafts && main.List.SelectedItem is MessageItem { Header.Draft: true } next && next.Header.Subject == main.Compose!.SubjectBox.Text, "discarding an open draft in Drafts goes to the next draft, not to other mail", main.Compose?.SubjectBox.Text);
        // The bin on the row itself.
        var other = D(main.Compose!.SubjectBox.Text == "Draft one" ? "Draft three" : "Draft one"); string kept = main.Compose!.SubjectBox.Text, gone = other.Header.Subject; main.Hover(other, true); await World.SettleAsync(120);
        var bin = World.All<Button>(main.View(other)).First(b => b.IsVisible && AutomationProperties.GetName(b).Contains("Discard", StringComparison.Ordinal)); bool ready = bin.IsEnabled; World.Click(bin); await World.UntilAsync(() => main.Rows.All(r => r.Header.Subject != gone), "the other draft to go");
        await World.SettleAsync(200); suite.Check(ready && main.Compose?.SubjectBox.Text == kept, "the bin on another draft's row discards that one and leaves the open one alone", $"{gone} gone, open {main.Compose?.SubjectBox.Text}");
        await w.Desk.DiscardAsync(main.Compose!.Id); await World.SettleAsync(300);

        // ---- Rows ----
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Count > 5, "the mail"); var open = main.Rows.First(r => !r.Header.Draft); await main.OpenAsync(open); var idle = main.Rows.First(r => !r.Header.Draft && r.Key != open.Key); main.Hover(idle, true); await World.SettleAsync(150);
        // Windows alone says where the pointer is. The check says it in its place.
        var over = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        var acts = World.All<Button>(main.View(idle)).Where(b => b.IsVisible && AutomationProperties.GetAutomationId(b) is "Row.Flag" or "Row.Delete" && b.IsEnabled).ToList();
        var lit = acts.Select(b => { var veil = (Border)b.Template.FindName("veil", b); Color Shade() => ((SolidColorBrush)veil.Background).Color; var none = Shade(); b.SetValue(over, true); var on = Shade(); b.ClearValue(over); bool red = AutomationProperties.GetAutomationId(b) == "Row.Delete"; return none.A == 0 && on.A > 0 && (red ? on.R - on.B > 60 : Math.Abs(on.R - on.B) <= 6) && Shade().A == 0; }).ToList();
        suite.Check(acts.Count == 2 && lit.All(x => x), "on an email that isn't open, Flag lights up in grey under the pointer and Delete in red, and both go dark again", $"{acts.Count}: {string.Join(" ", lit)}");
        main.Hover(idle, false); suite.Equal(0, World.Unhandled.Count, "nothing failed unseen");
    }
}

/// <summary>An answer carries the older emails as text, without their files. The reader shows those files where the older email begins, taken from the email itself.</summary>
sealed class ChainFileChecks : IChecks
{
    public string Area => "Files in a chain";
    public int Minimum => 20;
    public int Order => 26;
    const string Topic = "Quay lettering proofs", Again = "RE: " + Topic;

    internal static MimeMessage Letter(string from, string subject, string html, string? answers, params (string Name, byte[] Bytes)[] files)
    {
        var all = new Multipart("mixed") { new TextPart("html") { Text = html } };
        foreach (var (name, bytes) in files) all.Add(new MimePart("application", "octet-stream") { Content = new MimeContent(new MemoryStream(bytes)), ContentDisposition = new(ContentDisposition.Attachment), ContentTransferEncoding = ContentEncoding.Base64, FileName = name });
        var m = Reading.Letter(from, subject, all); if (answers != null) { m.InReplyTo = answers; m.References.Add(answers); } return m;
    }
    internal static string Head(string from, string sent, string subject) => $"<div style=\"border:none;border-top:solid #E1E1E1 1.0pt;padding:3.0pt 0cm 0cm 0cm\"><p class=\"MsoNormal\"><b><span style=\"font-size:11.0pt\">From:</span></b><span style=\"font-size:11.0pt\"> {from}<br><b>Sent:</b> {sent}<br><b>To:</b> Sam Haddad &lt;{Mail.Sam}&gt;<br><b>Subject:</b> {subject}</span></p></div><p>Older text under it.</p>";
    internal static string Us(DateTime t) => t.ToString("dddd, MMMM d, yyyy h:mm tt", CultureInfo.GetCultureInfo("en-US"));

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "chain-files", prefs: p => p.Theme = "Light"); var main = w.Main; var reader = main.Reader; var body = reader.Body;
        byte[] proof = Samples.Noise(9_001, 3), comments = Samples.Noise(7_003, 4), logo = PreferencesDriver.Png(40, 20, Colors.Teal);
        async Task<MessageHeader> Arrived(string from, string subject) { await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == subject && r.Header.From.Same(from)), subject, 20); return main.Row(h => h.Subject == subject && h.From.Same(from), subject).Header; }
        await main.NavigateAsync(new Place(ListScope.Latest));
        await w.PostAsync(Letter(Mail.Dana, Topic, "<p>The proofs.</p>", null, ("Proof sheet.pdf", proof), ("image001.png", logo))); var first = await Arrived(Mail.Dana, Topic);
        await w.PostAsync(Letter(Mail.Marcus, Again, "<p>My comments.</p>" + Head($"Dana &lt;{Mail.Dana}&gt;", Us(first.Sent.LocalDateTime), Topic), first.InternetMessageId, ("Comments.docx", comments))); var second = await Arrived(Mail.Marcus, Again);

        // The answer to the answer. Its writer's clock is three hours ahead and puts the day first, and at the bottom it quotes an email this mailbox never had.
        string far = second.Sent.UtcDateTime.AddHours(first.Sent.Offset.TotalHours + 3).ToString("dd MMMM yyyy HH:mm", CultureInfo.GetCultureInfo("en-GB")), farther = first.Sent.UtcDateTime.AddHours(first.Sent.Offset.TotalHours + 3).ToString("dddd, d MMMM yyyy 'at' HH:mm", CultureInfo.GetCultureInfo("en-GB"));
        await w.PostAsync(Letter(Mail.Tom, Again, "<p>All agreed.</p>" + Head($"&quot;Marcus&quot; &lt;{Mail.Marcus}&gt;", far, Again) + Head($"Dana &lt;{Mail.Dana}&gt;", farther, Topic) + Head("Someone Else &lt;someone@elsewhere.example&gt;", "Monday, 2 March 2026 09:00", Topic), second.InternetMessageId)); await Arrived(Mail.Tom, Again);
        async Task Open(string from, string subject) { await main.OpenAsync(main.Row(h => h.Subject == subject && h.From.Same(from), subject)); await World.SettleAsync(250); }
        string Files() => string.Join(" / ", reader.QuotedFiles.Select(q => string.Join(",", q.Names)));

        await Open(Mail.Tom, Again);
        suite.Equal("Comments.docx / Proof sheet.pdf / ", Files(), "each quoted email is found by the reference its answer carries, in another time zone and another way to write the date, and one that isn't in the mailbox is left alone. The logo of a signature is no file");
        suite.Equal(0, reader.Files.Items.Count, "the open email itself has no files, and its own list says so");
        string placed = await body.PageAsync("[...document.querySelectorAll('[data-quoted]')].map(e => (e.previousSibling?.textContent ?? '').trim().split(/(?=Subject:)/).pop().replace(/\\s+/g,' ') + '>' + [...e.querySelectorAll('a[data-file]')].map(a => a.innerText.replace(/[^ -~]/g,'').trim()).join(',')).join('|')");
        suite.Check(placed.Split('|') is [var a, var b, var c] && a == $"Subject: {Again}>Comments.docx" && b == $"Subject: {Topic}>Proof sheet.pdf" && c == $"Subject: {Topic}>", "the files stand right under the Subject line of the email they came with", placed);
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "chain-files-light.png")); double contrast = (await body.ContrastAsync()).Worst; suite.Check(contrast >= 4.5, "their names are easy to read", contrast.ToString("0.0", CultureInfo.InvariantCulture));

        // ---- Opening ----
        var core = body.CoreWebView2!; string? opened = null; AttachmentStrip.Launched = p => opened = p;
        async Task<Point> Middle(int n, string part = "data-file") { var at = JsonSerializer.Deserialize<double[]>(await core.ExecuteScriptAsync($"(() => {{ const e = document.querySelectorAll('[data-quoted] a[{part}]')[{n}]; e.scrollIntoView({{block:'center'}}); const r = e.getBoundingClientRect(); return [r.x + r.width / 2, r.y + r.height / 2] }})()"))!; return new(at[0], at[1]); }
        async Task Press(Point p, int count, string button = "left") { foreach (var type in new[] { "mousePressed", "mouseReleased" }) await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x = p.X, y = p.Y, button, buttons = type == "mousePressed" ? button == "left" ? 1 : 2 : 0, clickCount = count })); }
        try
        {
            var one = await Middle(1); await Press(one, 1); await World.SettleAsync(900);
            suite.Check(opened == null && await body.PageAsync("document.activeElement.innerText.includes('Proof sheet')") == "true" && body.Shown == reader.Row!.Key, "one click chooses such a file and opens nothing");
            await Press(one, 1); await Press(one, 2); await World.UntilAsync(() => opened != null, "the file"); suite.Check(Path.GetFileName(opened)!.Contains("Proof sheet", StringComparison.Ordinal) && File.ReadAllBytes(opened!).SequenceEqual(proof), "a double click opens it: the bytes of the older email's own file", opened);
            opened = null; var two = await Middle(0); await Press(two, 1); await Press(two, 2); await World.UntilAsync(() => opened != null, "the other file"); suite.Check(File.ReadAllBytes(opened!).SequenceEqual(comments), "and each file is the one of the email it stands under", opened);
            await Press(await Middle(1), 1, "right"); ContextMenu? Menu() => PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(World.All<ContextMenu>).FirstOrDefault(m => m.IsOpen);
            await World.UntilAsync(() => Menu() != null, "the menu of the file"); var menu = Menu()!; var offers = menu.Items.OfType<MenuItem>().Select(i => i.Header?.ToString()).ToList(); suite.Check(offers.SequenceEqual(["Open", "Save as…", "Save with date and sender…", "Copy"]), "a right-click offers to open, save or copy it", string.Join(",", offers));
            string target = Path.Combine(suite.Folder("chain-saved"), "Kept.pdf"); AttachmentStrip.SavePath = _ => target; World.Click(menu.Items.OfType<MenuItem>().First(i => i.Header?.ToString() == "Save as…")); await World.UntilAsync(() => File.Exists(target), "the saved file"); menu.IsOpen = false; await World.SettleAsync(200); suite.Check(File.ReadAllBytes(target).SequenceEqual(proof), "and Save as writes exactly that file");
            // ---- Like the files above the text: an arrow for the menu, and a drag ----
            suite.Equal("2/2", await body.PageAsync("document.querySelectorAll('[data-quoted] a[data-file]').length + '/' + document.querySelectorAll('[data-quoted] a[data-more]').length"), "each such file has an arrow beside its name"); suite.Equal("More for Proof sheet.pdf", await body.PageAsync("document.querySelectorAll('[data-quoted] a[data-more]')[1].getAttribute('aria-label')"), "which says what it is for");
            opened = null; await Press(await Middle(1, "data-more"), 1); await World.UntilAsync(() => Menu() != null, "the menu of the arrow"); menu = Menu()!; offers = menu.Items.OfType<MenuItem>().Select(i => i.Header?.ToString()).ToList(); var plate = JsonSerializer.Deserialize<double[]>(await core.ExecuteScriptAsync("(() => { const r = document.querySelectorAll('[data-quoted] a[data-file]')[1].parentElement.getBoundingClientRect(); return [r.left, r.bottom] })()"))!;
            suite.Check(offers.SequenceEqual(["Open", "Save as…", "Save with date and sender…", "Copy"]) && opened == null && Math.Abs(menu.PlacementRectangle.Left - plate[0]) < 1.5 && Math.Abs(menu.PlacementRectangle.Bottom - plate[1]) < 1.5, "one press of the arrow opens the same menu, right under the file, and not the file itself", $"{string.Join(",", offers)} at {menu.PlacementRectangle}, plate {plate[0]:0} {plate[1]:0}"); menu.IsOpen = false; await World.SettleAsync(150);
            async Task Drag(Point p, params (double X, double Y)[] way)
            {
                async Task Send(string type, double x, double y, int buttons) => await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x, y, button = "left", buttons, clickCount = 1 }));
                await Send("mousePressed", p.X, p.Y, 1); foreach (var (x, y) in way) await Send("mouseMoved", p.X + x, p.Y + y, 1); await Send("mouseReleased", p.X + way[^1].X, p.Y + way[^1].Y, 0);
            }
            var dragged = new List<string>(); AttachmentStrip.Dragged = d => dragged.AddRange(d.GetFileDropList().Cast<string>());
            await Drag(await Middle(1), (2, 1), (3, 2)); await World.SettleAsync(500); suite.Equal(0, dragged.Count, "a hand that trembles while it presses drags nothing");
            await Drag(await Middle(1), (4, 2), (20, 14), (60, 40)); await World.UntilAsync(() => dragged.Count > 0, "the dragged file"); await World.SettleAsync(300);
            suite.Check(dragged.Count == 1 && Path.GetFileName(dragged[0]).Contains("Proof sheet", StringComparison.Ordinal) && File.ReadAllBytes(dragged[0]).SequenceEqual(proof) && opened == null && body.Shown == reader.Row!.Key, "a drag hands Windows that very file, once, and opens nothing", string.Join(",", dragged));
            dragged.Clear(); await Drag(await Middle(0), (30, 10)); await World.UntilAsync(() => dragged.Count > 0, "the other dragged file"); suite.Check(File.ReadAllBytes(dragged[0]).SequenceEqual(comments), "each its own", string.Join(",", dragged));
        }
        finally { AttachmentStrip.Launched = null; AttachmentStrip.SavePath = null; AttachmentStrip.Dragged = null; }

        // ---- What leaves the reader ----
        var last = main.Compose; World.Click(World.ById<Button>(reader, "Reader.Reply")); var reply = await main.ComposerAsync(last); string writing = await reply.Editor.HtmlAsync();
        suite.Check(writing.Contains("Older text under it.", StringComparison.Ordinal) && !writing.Contains("Proof sheet", StringComparison.Ordinal) && !writing.Contains("data-quoted", StringComparison.Ordinal), "an answer quotes the email as it was sent, without what the reader adds"); await w.Desk.DiscardAsync(reply.Id); await World.SettleAsync(300);

        // ---- A chain with a missing link, and doubt ----
        async Task<string> Read(string from, string subject, string html, string? answers = null) { await w.PostAsync(Letter(from, subject, html, answers)); await Arrived(from, subject); await Open(from, subject); return Files(); }
        string Of(DateTime t, string subject = Topic, string? who = null) => Head(who ?? $"Dana &lt;{Mail.Dana}&gt;", Us(t), subject); var sent = first.Sent.LocalDateTime;
        suite.Equal("Proof sheet.pdf", await Read(Mail.Priya, Again, "<p>No link</p>" + Of(sent)), "without a reference an older email is known by its sender, its minute and its subject");
        suite.Equal("", await Read(Mail.Jonas, Again, "<p>Seven minutes off</p>" + Of(sent.AddMinutes(-7))), "but not when the minute is another one");
        suite.Equal("", await Read(Mail.Leen, Again, "<p>Somebody else</p>" + Of(sent, who: $"Dana &lt;{Mail.Tom}&gt;"), first.InternetMessageId), "nor when the header names another sender, whatever the reference says");
        suite.Equal("", await Read(Mail.Leen, "Another matter", "<p>Not this one</p>" + Of(sent)), "nor from an email about something else");
        suite.Equal("Proof sheet.pdf", await Read(Mail.Marcus, "FW: " + Topic, $"<div>Look</div><div class=\"gmail_quote\"><div class=\"gmail_attr\">On {sent.ToString("ddd, MMM d, yyyy 'at' h:mm tt", CultureInfo.GetCultureInfo("en-US"))} Dana &lt;<a href=\"mailto:{Mail.Dana}\">{Mail.Dana}</a>&gt; wrote:<br></div><blockquote>The proofs.</blockquote></div>", first.InternetMessageId), "the one line other programs write instead of a header is understood too");
        suite.Equal("", await Read(Mail.Tom, "Forged", "<p>See <span data-quoted=\"0\"><a href=\"https://message.correspo.invalid/file/0/0\">Proof sheet.pdf</a></span></p>"), "a sender can't write such a file into an email");
        suite.Equal("0", await body.PageAsync("document.querySelectorAll('[data-quoted]').length"), "the mark for it is taken out of what they wrote");
        await w.PostAsync(Reading.Letter(Mail.Dana, "Plain " + Topic, new TextPart("plain") { Text = $"Hello\n\n-----Original Message-----\nFrom: Dana <{Mail.Dana}>\nSent: {Us(sent)}\nTo: Sam Haddad\nSubject: {Topic}\n\nThe proofs." })); await Arrived(Mail.Dana, "Plain " + Topic); await Open(Mail.Dana, "Plain " + Topic);
        suite.Check(reader.QuotedFiles.Count == 1 && reader.QuotedFiles[0].Email == null, "a plain email's older part is recognised, and without a link and under another subject nothing is claimed", Files());

        w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await Open(Mail.Tom, Again); await World.SettleAsync(300); contrast = (await body.ContrastAsync()).Worst; suite.Check(contrast >= 4.5 && Files() == "Comments.docx / Proof sheet.pdf / ", "on a dark page the files are there as well and their names easy to read", contrast.ToString("0.0", CultureInfo.InvariantCulture));
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "chain-files-dark.png"));
        var clock = System.Diagnostics.Stopwatch.StartNew(); var heads = Enumerable.Repeat(new QuotedHead("Nobody", [new(2026, 3, 2, 9, 0, 0)], Topic), 40).ToArray(); await w.Desk.Work.Mailbox.QuotedAsync(reader.Row!.Key, heads, default); suite.Metric("Looking up 40 quoted emails", $"{clock.Elapsed.TotalMilliseconds:0} ms");
        suite.Equal(0, World.Unhandled.Count, "nothing failed unseen");
    }
}
