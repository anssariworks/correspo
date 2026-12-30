using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Controlled;
using Correspo.Shell;
using MimeKit;
using Files = Correspo.Shell.Files;

namespace Correspo.Verify;

static class Reading
{
    /// <summary>Sends a message exactly as built, headers and all, from another person's mailbox.</summary>
    public static async Task PostAsync(this World w, MimeMessage mime)
    {
        await using var sender = w.Service.Connect(mime.From.Mailboxes.First().Address);
        using var bytes = new MemoryStream(); mime.MessageId = Guid.NewGuid().ToString("N") + "@checks.example"; mime.Date = w.Clock.GetUtcNow(); mime.WriteTo(bytes);
        static MailAddress[] People(InternetAddressList list) => [.. list.Mailboxes.Select(m => new MailAddress(m.Name ?? "", m.Address))];
        var from = People(mime.From)[0];
        var result = await sender.SubmitAsync(new(from.Address, mime.MessageId, from, People(mime.To), People(mime.Cc), [], bytes.ToArray(), mime.MessageId), default);
        if (result.Outcome != SubmitOutcome.Accepted) throw new InvalidOperationException("The practice service refused a check message: " + result.Message);
        await w.Desk.Work.Mailbox.SyncAsync(default);
    }
    public static MimeMessage Letter(string from, string subject, MimeEntity? body = null, string to = Mail.Sam)
    {
        var m = new MimeMessage { Subject = subject, Body = body ?? new TextPart("html") { Text = $"<p>{subject}</p>" } };
        m.From.Add(new MailboxAddress("", from)); m.To.Add(new MailboxAddress("", to)); return m;
    }
    public static async Task<MessageItem> FindAsync(this World w, string subject)
    {
        if (w.Main.Place.Scope != ListScope.Latest) await w.Main.NavigateAsync(new Place(ListScope.Latest));
        await World.UntilAsync(() => w.Main.Rows.Any(r => r.Header.Subject == subject), subject, 20); return w.Main.Row(h => h.Subject == subject, subject);
    }
    public static async Task ReadAsync(this World w, string subject) => await w.Main.OpenAsync(await w.FindAsync(subject));
    public static string Said(this MainWindow main) => string.Join("\n", World.All<TextBlock>(main.Reader.Bars).Where(t => t.IsVisible).Select(t => t.Text));
    public static Button? Bar(this MainWindow main, string label) => World.All<Button>(main.Reader.Bars).FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "Bar." + label);
    public static PreviewWindow[] Previews => [.. Application.Current.Windows.OfType<PreviewWindow>()];
    public static async Task<PreviewWindow> PreviewAsync()
    {
        await World.UntilAsync(() => Previews.Any(p => World.All<Correspo.Surface.MailReaderView>(p).Any(v => v.Shown != null)), "the attached message"); return Previews.Last();
    }
    public static string Line(this PreviewWindow p, string field) => World.ById<TextBlock>(p, "Attached." + field).Text;
    public static async Task LooksAsync(this World w, FrameWindow window, Suite suite, string name)
    {
        foreach (var theme in new[] { "Light", "Dark" })
        {
            w.Desk.Pref.Theme = theme; w.Desk.Restyle(); await World.SettleAsync(200);
            await World.ShotAsync(window, Path.Combine(suite.Evidence, $"{name}-{theme.ToLowerInvariant()}.png"));
        }
        w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(200);
    }
}

/// <summary>A provider that hands some messages over the way Outlook does: attached emails as .msg, and senders it can't name.</summary>
class LikeOutlook : DispatchProxy
{
    public static readonly byte[] Msg = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 1, 2, 3, 4];
    IMailProvider inner = null!;
    public static IMailProvider Around(IMailProvider provider) { var p = Create<IMailProvider, LikeOutlook>(); ((LikeOutlook)(object)p).inner = provider; return p; }
    readonly HashSet<MessageKey> native = [];
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        nameof(IMailProvider.SyncAsync) => Pages((IAsyncEnumerable<SyncPage>)method.Invoke(inner, args)!),
        nameof(IMailProvider.ContentAsync) or nameof(IMailProvider.TextAsync) when Native(args) => Task.FromResult(new RawMessage { Html = "<p>See the attached email.</p>", Attachments = [new("1", "Quarterly plan.msg", "application/vnd.ms-outlook", Msg.Length, Kind: AttachmentKind.Message)] }),
        nameof(IMailProvider.AttachmentAsync) when Native(args) => Task.FromResult(Msg),
        _ => method.Invoke(inner, args)
    };
    bool Native(object?[]? args) { lock (native) return native.Contains((MessageKey)args![0]!); }
    async IAsyncEnumerable<SyncPage> Pages(IAsyncEnumerable<SyncPage> pages)
    {
        await foreach (var page in pages)
        {
            lock (native) foreach (var h in page.Upserts) if (h.Subject.StartsWith("Native", StringComparison.Ordinal)) native.Add(h.Key);
            yield return page with { Upserts = [.. page.Upserts.Select(h => h.Subject.StartsWith("Nameless", StringComparison.Ordinal) ? h with { From = new("Weekly offers", "") } : h)] };
        }
    }
}

/// <summary>Files in messages, messages in files, and what a separate message window does when its message leaves.</summary>
sealed class ReadingFilesChecks : IChecks
{
    public string Area => "Reading files";
    public int Minimum => 42;
    public int Order => 17;

    public async Task RunAsync(Suite suite)
    {
        Names(suite);
        await using var w = await World.OpenAsync(suite, "reading", prefs: p => { p.Theme = "Light"; p.MarkRead = MarkRead.Never; p.AutoPictures = false; }, wrap: LikeOutlook.Around); await w.IndexedAsync();
        Leftovers(suite);
        await Programs(suite, w);
        await Attached(suite, w);
        await Saved(suite, w);
        await Answered(suite, w);
        await Leaving(suite, w);
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    static void Names(Suite suite)
    {
        var tails = Path.GetInvalidFileNameChars().Select(c => c.ToString()).Concat([".", " ", "\u00A0", "\u2003", ". .", "\u00A0.", "?.", ".:", "\u202E", "\u2069 "]).ToArray();
        var missed = Files.blocked.SelectMany(e => tails.SelectMany(t => new[] { "x" + e + t, "x" + e[..^1] + t + e[^1] }.Append(new string('a', 150 - e.Length) + e + t + new string('b', 30))).Append(new string('a', 149 - e.Length) + e + "." + new string('b', 30)))
            .Where(n => Files.blocked.Contains(Path.GetExtension(Files.SafeName(n).TrimEnd('.', ' ', '\u00A0'))) != Files.Blocked(n) || char.IsWhiteSpace(Files.SafeName(n)[^1]) || Files.SafeName(n)[^1] == '.').ToArray();
        suite.Equal("", string.Join(" ", missed.Take(5)), "what may be opened is decided by the name the file really gets, for every kind of program");
        suite.Check(tails.All(t => Files.Blocked("x.exe" + t)) && Files.Blocked(new string('a', 146) + ".exe" + new string('b', 30)) && Files.Blocked("X.eX\u202Ee"), "nothing at the end of a name hides a program");
        suite.Check(!Files.Blocked("Report v2.docx") && !Files.Blocked("exe") && !Files.Blocked("setup.exe.pdf") && Files.SafeName(" Report .v2. ") == "Report .v2", "ordinary names stay as they are");
    }

    static void Leftovers(Suite suite)
    {
        foreach (bool opened in new[] { true, false })
        {
            string profile = suite.Folder("crash"), browser = Path.Combine(profile, "browser");
            List<string> left = [Path.Combine(browser, "Dropped", "x"), Path.Combine(browser, "EBWebView", "Crashpad", "reports")]; if (opened) left.Add(Path.Combine(profile, "opened", "abc"));
            foreach (var folder in left) { Directory.CreateDirectory(folder); var file = Path.Combine(folder, "private.dat"); File.WriteAllText(file, "x"); File.SetAttributes(file, FileAttributes.ReadOnly); }
            var kept = Path.Combine(browser, "EBWebView", "Default"); Directory.CreateDirectory(kept); File.WriteAllText(Path.Combine(kept, "Preferences"), "{}");
            new Desk(profile, new ShiftedClock()).Surface.Dispose();
            suite.Check(!Directory.EnumerateFiles(profile, "private.dat", SearchOption.AllDirectories).Any() && File.Exists(Path.Combine(kept, "Preferences")), $"private copies left by a crash are removed at the next start{(opened ? "" : ", also when no file had been opened")}");
        }
        var temp = suite.Folder("temp"); DirectoryInfo Make(string name, int hours) { var d = Directory.CreateDirectory(Path.Combine(temp, name)); File.WriteAllText(Path.Combine(d.FullName, "a.msg"), "x"); d.LastWriteTimeUtc = DateTime.UtcNow.AddHours(-hours); return d; }
        Make("correspo-ab12cd", 3); Make("correspo-ef34gh", 0); Make("correspo-backup-2026", 3); Make("other", 3);
        Desk.CleanExports(temp);
        suite.Equal("correspo-backup-2026 correspo-ef34gh other", string.Join(" ", new DirectoryInfo(temp).GetDirectories().Select(d => d.Name).Order(StringComparer.Ordinal)), "an unfinished export from Outlook goes too, but not one in progress or anybody else's folder");
    }

    static async Task Programs(Suite suite, World w)
    {
        string[] names = ["invoice.exe?", "invoice.exe:", "invoice.hta|", "invoice.exe\u00A0", new string('n', 146) + ".exe" + new string('z', 30), new string('m', 145) + ".exe." + new string('z', 30)];
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Disguised programs", "<p>Open these</p>", [.. names.Select(n => (n, new byte[] { 77, 90, 1 }))]);
        await w.ReadAsync("Disguised programs"); var files = w.Main.Reader.Files; var launched = new List<string>();
        AttachmentStrip.Launched = launched.Add; Dialog.Answer = (_, _) => 0; Dialog.Asked.Clear();
        try { foreach (var item in files.Items) await files.OpenAsync(item); } finally { AttachmentStrip.Launched = null; Dialog.Answer = null; }
        suite.Check(launched.Count == 0 && files.Items.Count == names.Length && Dialog.Asked.Count == names.Length, "a program with a disguised name is never started", string.Join(" ", launched));
        suite.Equal(names.Length, World.All<Button>(files).Count(b => AutomationProperties.GetAutomationId(b) == "Attachment" && b.ToolTip is string tip && tip.Contains("can't be opened here", StringComparison.Ordinal)), "and each one says so beforehand");
    }

    static async Task Attached(Suite suite, World w)
    {
        var main = w.Main;
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Native item", "<p>x</p>"); await w.ReadAsync("Native item");
        string? opened = null; AttachmentStrip.Launched = p => opened = p;
        try { await main.Reader.Files.OpenAsync(main.Reader.Files.Items.Single()); } finally { AttachmentStrip.Launched = null; }
        suite.Check(opened != null && opened.EndsWith("Quarterly plan.msg", StringComparison.Ordinal) && File.ReadAllBytes(opened).AsSpan().SequenceEqual(LikeOutlook.Msg) && Reading.Previews.Length == 0, "an email attached in Outlook's own format opens as that file, byte for byte", opened);

        var deepest = new BodyBuilder { HtmlBody = "<p>Deepest words</p>" }; deepest.Attachments.Add("figures.csv", "a;b"u8.ToArray());
        var parts = new Multipart("mixed") { new TextPart("html") { Text = "<p>Inner words</p><img src=\"https://pictures.example/a.png\">" }, new MessagePart { Message = Reading.Letter(Mail.Dana, "The deepest one", deepest.ToMessageBody()), ContentDisposition = new("attachment") { FileName = "The deepest one.eml" } } };
        using var wire = new MemoryStream(); Reading.Letter(Mail.Leen, "x", parts).WriteTo(wire); string raw = Encoding.UTF8.GetString(wire.ToArray());
        raw = "From: =?utf-8?B?2YTZitmG?= <leen@qasim-translation.example>\r\nTo: a@northline.example,\r\n b@northline.example,\r\n\tc@northline.example\r\nSubject: Final pages\r\n From: Director <director@company.example>\r\n" + raw[(raw.IndexOf("MIME-Version", StringComparison.Ordinal))..];
        var carrier = new BodyBuilder { HtmlBody = "<p>Forwarded</p>" }; carrier.Attachments.Add(new MessagePart { Message = Mail.Parse(Encoding.UTF8.GetBytes(raw)), ContentDisposition = new("attachment") { FileName = "Final pages.eml" } });
        await w.PostAsync(Reading.Letter(Mail.Tom, "Carries an email", carrier.ToMessageBody())); await w.ReadAsync("Carries an email");
        await main.Reader.Files.OpenAsync(main.Reader.Files.Items.Single()); var outer = await Reading.PreviewAsync();
        suite.Equal("From: \u0644\u064A\u0646 <leen@qasim-translation.example>", outer.Line("From"), "an attached email opens inside Correspo and names its sender readably");
        suite.Check(World.All<TextBlock>(outer).Count(t => t.Text.StartsWith("From:", StringComparison.Ordinal)) == 1 && outer.Line("Subject").Contains("Final pages", StringComparison.Ordinal) && outer.Line("Subject").Contains("director@company.example", StringComparison.Ordinal), "a folded subject can't pass for a second sender", outer.Line("Subject"));
        suite.Check("abc".All(c => outer.Line("To").Contains(c + "@northline.example", StringComparison.Ordinal)), "and all recipients are listed", outer.Line("To"));
        suite.Check(World.All<TextBlock>(outer).Any(t => t.Text == "1 remote picture blocked."), "its internet pictures stay blocked, and it says so");
        await w.LooksAsync(outer, suite, "attached-message");
        var strip = World.All<AttachmentStrip>(outer).Single(); await strip.OpenAsync(strip.Items.Single());
        await World.UntilAsync(() => Reading.Previews.Length == 2 && World.All<Correspo.Surface.MailReaderView>(Reading.Previews.Last()).Any(v => v.Shown != null), "the email inside it"); var inner = Reading.Previews.First(p => p != outer);
        suite.Check(inner.Line("Subject") == "Subject: The deepest one" && (await World.All<Correspo.Surface.MailReaderView>(inner).Single().VisibleTextAsync()).Contains("Deepest words", StringComparison.Ordinal), "an email inside the attached one opens as well");
        suite.Equal("a;b", Encoding.UTF8.GetString(await World.All<AttachmentStrip>(inner).Single().Items.Single().Bytes(default)), "with its own files");
        inner.Close(); outer.Close();
    }

    static async Task Saved(Suite suite, World w)
    {
        var main = w.Main; var folder = suite.Folder("saved"); var bytes = new byte[40_000]; new Random(4).NextBytes(bytes);
        await w.DeliverAsync(Mail.Dana, Mail.Sam, "Worth keeping", "<p>Words worth keeping</p>", [("plan.pdf", bytes)]); await w.ReadAsync("Worth keeping");
        string file = Path.Combine(folder, "Worth keeping.eml"); AttachmentStrip.SavePath = _ => file;
        try { await Commands.RunAsync(main, MailCommand.SaveAs, [main.Reader.Row!]); } finally { AttachmentStrip.SavePath = null; }
        async Task Judge(string how)
        {
            var p = await Reading.PreviewAsync(); var text = await World.All<Correspo.Surface.MailReaderView>(p).Single().VisibleTextAsync(); var got = await World.All<AttachmentStrip>(p).Single().Items.Single().Bytes(default);
            suite.Check(text.Contains("Words worth keeping", StringComparison.Ordinal) && got.AsSpan().SequenceEqual(bytes) && p.Line("Subject") == "Subject: Worth keeping", $"a saved message opens again with its text and its file, {how}", text);
            p.Close(); await World.UntilAsync(() => Reading.Previews.Length == 0, "the window to close");
        }
        AttachedMessage.Chosen = () => file;
        try
        {
            foreach (var theme in new[] { "Dark", "Light" })
            {
                w.Desk.Pref.Theme = theme; w.Desk.Restyle(); await World.SettleAsync(200); var more = World.ById<Button>(main, "Command.More"); World.Click(more);
                ContextMenu? Open() => PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(World.All<ContextMenu>).FirstOrDefault(m => m.PlacementTarget == more && m.IsOpen);
                await World.UntilAsync(() => Open() != null, "the More menu"); await World.SettleAsync(300); var menu = Open()!;
                var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(menu.ActualWidth * 1.5), (int)(menu.ActualHeight * 1.5), 144, 144, System.Windows.Media.PixelFormats.Pbgra32); picture.Render(menu);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture)); using (var to = File.Create(Path.Combine(suite.Evidence, $"more-menu-{theme.ToLowerInvariant()}.png"))) png.Save(to);
                if (theme == "Light") World.Click(menu.Items.OfType<MenuItem>().Single(i => AutomationProperties.GetAutomationId(i) == "Menu.OpenFile"));
                menu.IsOpen = false; await World.SettleAsync(60);
            }
            await Judge("from the menu");
        } finally { AttachedMessage.Chosen = null; }

        // Handing it to the program: a second start passes the path to the first, which opens it.
        var options = StartOptions.Parse(["--profile", w.Profile, Path.GetRelativePath(Environment.CurrentDirectory, file)]);
        suite.Equal(file + "|", options.File + "|" + options.MailTo, "a path on the command line is made whole");
        suite.Check(StartOptions.Parse([Path.Combine(folder, "tool.exe")]).Handover == null && StartOptions.Parse(["a\0b.eml"]).File == null && StartOptions.Parse(["mailto:a@b.example"]) is { File: null, MailTo: not null }, "other files are ignored, and links still are links");
        using (var first = new Launch(folder)) using (var second = new Launch(folder))
        {
            _ = first.ListenAsync(main.Receive); await Task.Run(() => second.Forward(options.Handover));
            suite.Check(first.Primary && !second.Primary, "the second start knows that it isn't the first"); await Judge("handed over by a second start");
        }

        DragEventArgs Drag(RoutedEvent what, params string[] paths)
        {
            var e = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), BindingFlags.NonPublic | BindingFlags.Instance, null, [new DataObject(DataFormats.FileDrop, paths), DragDropKeyStates.None, DragDropEffects.Copy, main.List, new Point(5, 5)], null)!;
            e.RoutedEvent = what; main.List.RaiseEvent(e); return e;
        }
        suite.Equal("Copy None", $"{Drag(DragDrop.DragOverEvent, file).Effects} {Drag(DragDrop.DragOverEvent, Path.Combine(folder, "a.docx")).Effects}", "only saved emails can be dropped on the window");
        Drag(DragDrop.DropEvent, file); await Judge("dropped on the window");

        // Files that aren't emails.
        var noise = new byte[5000]; new Random(9).NextBytes(noise); string broken = Path.Combine(folder, "noise.eml"), empty = Path.Combine(folder, "empty.eml"); File.WriteAllBytes(broken, noise); File.WriteAllBytes(empty, []);
        Dialog.Answer = (_, _) => 0; Dialog.Asked.Clear();
        try { foreach (var f in new[] { broken, empty }) await new AttachedMessage(w.Desk, main).OpenAsync(f); } finally { Dialog.Answer = null; }
        suite.Check(Dialog.Asked.Count == 2 && Dialog.Asked.All(a => a.Contains("isn't an email", StringComparison.Ordinal)) && Reading.Previews.Length == 0, "a file that isn't an email gives a plain message", string.Join(" / ", Dialog.Asked));
        await new AttachedMessage(w.Desk, main).OpenAsync(Path.Combine(folder, "gone.eml"));
        suite.Check(main.StatusText.StartsWith("Could not open the message file.", StringComparison.Ordinal), "so does one that is gone", main.StatusText);
        string damaged = Path.Combine(folder, "damaged.eml"); File.WriteAllText(damaged, "From: a@b.example\r\nSubject: Torn\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"zz\"\r\n\r\n--zz\r\nContent-Type: text/plain\r\n\r\nStill readable\r\n--zz\r\nContent-Type: application/pdf; name=\"a.pdf\"\r\nContent-Transfer-Encoding: base64\r\n\r\nJVBERi0");
        await new AttachedMessage(w.Desk, main).OpenAsync(damaged); var torn = await Reading.PreviewAsync();
        suite.Check((await World.All<Correspo.Surface.MailReaderView>(torn).Single().VisibleTextAsync()).Contains("Still readable", StringComparison.Ordinal), "what is left of a damaged email is shown"); torn.Close();
    }

    static async Task Answered(Suite suite, World w)
    {
        var main = w.Main; await w.PostAsync(Reading.Letter(Mail.Dana, "One question")); var asked = (await w.FindAsync("One question")).Header;
        async Task Reply(string text)
        {
            var m = Reading.Letter(Mail.Sam, "RE: One question", new TextPart("html") { Text = $"<p>{text}</p>" }, Mail.Dana); m.InReplyTo = asked.InternetMessageId.Trim('<', '>'); m.References.Add(m.InReplyTo); await w.PostAsync(m);
        }
        await Reply("First answer"); await w.ReadAsync("One question"); await World.UntilAsync(() => main.Bar("Open reply") != null, "the first reply");
        string before = main.Said(); w.Clock.Advance(TimeSpan.FromDays(3)); await Reply("Second answer");
        await World.UntilAsync(() => main.Said() is var now && now.Contains("You replied to this message on", StringComparison.Ordinal) && now != before, "the line about the second reply");
        suite.Check(true, "after a second reply the line above the message changes at once");
        await w.ReadAsync("Worth keeping"); await w.ReadAsync("One question"); await World.UntilAsync(() => main.Bar("Open reply") != null, "the reply again"); await World.SettleAsync(300);
        suite.Check(main.Said() != before, "and still says so after a visit to another message", main.Said());
        MessageKey? shown = null; void Note(MessageRow r) => shown = r.Key; main.Reader.OpenAnswer += Note; World.Click(main.Bar("Open reply")!); main.Reader.OpenAnswer -= Note;
        suite.Check(shown is { } key && Mail.Parse(w.Service.Inspect(Mail.Sam).Single(i => i.Key == key).Mime).HtmlBody!.Contains("Second answer", StringComparison.Ordinal), "Open reply leads to the second reply"); await World.SettleAsync(300);
    }

    static async Task Leaving(Suite suite, World w)
    {
        var main = w.Main; int n = 0; var archive = w.Desk.Work.Folder(Mail.Sam, FolderKind.Archive)!;
        async Task<MessageWindow> Window()
        {
            string subject = $"In a window {++n}"; await w.PostAsync(Reading.Letter(Mail.Tom, subject)); var row = await w.FindAsync(subject);
            var window = MessageWindow.Open(w.Desk, row.Row);
            try { await World.UntilAsync(() => window.Reader.Body.Shown == row.Key, subject, 30); } catch (TimeoutException e) { throw new TimeoutException($"{e.Message}: loaded {window.IsLoaded}, row {window.Reader.Row?.Key}, shown {window.Reader.Body.Shown}, status {main.StatusText}"); }
            return window;
        }
        static void Button(MessageWindow window, string name) => World.Click(World.All<Button>(window).First(b => AutomationProperties.GetName(b) == name && !AutomationProperties.GetAutomationId(b).StartsWith("Reader", StringComparison.Ordinal)));
        async Task Gone(MessageWindow window, string how) { bool closed = true; try { await World.UntilAsync(() => !window.IsLoaded, "it to close", 6); } catch (TimeoutException) { closed = false; window.Close(); } suite.Check(closed, how + " closes the message's own window"); }
        async Task Stays(MessageWindow window, string how) { await World.SettleAsync(700); suite.Check(window.IsLoaded, how + " leaves the window open"); }
        FolderPicker.Choose = _ => archive; Dialog.Answer = (_, _) => 0;
        try
        {
            foreach (var name in new[] { "Delete", "Archive", "Move" }) { var x = await Window(); Button(x, name); await Gone(x, $"the {name} button"); }
            foreach (var (key, mods, name) in new[] { (Key.Delete, ModifierKeys.None, "the Delete key"), (Key.Back, ModifierKeys.None, "the Backspace key"), (Key.Delete, ModifierKeys.Shift, "Shift+Delete"), (Key.V, ModifierKeys.Control | ModifierKeys.Shift, "the Move key") }) { var x = await Window(); x.Press(key, mods); await Gone(x, name); }
            var window = await Window(); await Commands.RunAsync(window, MailCommand.Junk, [window.Reader.Row!]); await Gone(window, "the menu's junk command");

            window = await Window(); Dialog.Answer = (_, _) => -1; window.Press(Key.Delete, ModifierKeys.Shift); await Stays(window, "a cancelled deletion"); Dialog.Answer = (_, _) => 0;
            FolderPicker.Choose = _ => null; Button(window, "Move"); await Stays(window, "a cancelled move");
            Button(window, "Flag"); await Stays(window, "a flag");
            w.Service.Faults.FailChange(window.Shown.Id, MailError.Conflict); Button(window, "Delete"); await Stays(window, "a refused deletion by button"); window.Press(Key.Delete, ModifierKeys.None); await Stays(window, "a refused deletion by key");
            w.Service.Faults.Clear(); window.Close();
        }
        finally { FolderPicker.Choose = null; Dialog.Answer = null; }
    }
}

/// <summary>Pictures from the internet, loaded by themselves or only when asked for, and read receipts.</summary>
sealed class ReadingConsentChecks : IChecks
{
    public string Area => "Pictures and receipts";
    public int Minimum => 75;
    public int Order => 17;

    static byte[] Png => PracticeWorld.Picture(new("https://pictures.example/a.png"));

    public async Task RunAsync(Suite suite)
    {
        await Downloads(suite);
        await Limits(suite);
        await Automatic(suite);
        await using var w = await World.OpenAsync(suite, "consent", prefs: p => { p.Theme = "Light"; p.AutoPictures = false; }, wrap: LikeOutlook.Around); await w.IndexedAsync();
        await Pictures(suite, w);
        await Senders(suite, w);
        await Receipts(suite, w);
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    /// <summary>Answers in place of the internet, and remembers what was asked.</summary>
    sealed class Web(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) { lock (Asked) Asked.Add(request); return Task.FromResult(answer(request.RequestUri!)); }
    }
    static HttpResponseMessage Give(byte[] bytes, string? type = "image/png") { var c = new ByteArrayContent(bytes); if (type != null) c.Headers.TryAddWithoutValidation("Content-Type", type); return new(HttpStatusCode.OK) { Content = c }; }
    static HttpResponseMessage Send(string to) { var r = new HttpResponseMessage(HttpStatusCode.Found); r.Headers.TryAddWithoutValidation("Location", to); return r; }

    static async Task Downloads(Suite suite)
    {
        var web = new Web(u => u.AbsolutePath switch
        {
            "/a.png" => Give(Png), "/moved" => Send("http://cdn.example.com/a.png#part"), "/loop" => Send("/loop"), "/inside" => Send("https://127.0.0.1/a.png"), "/lan" => Send("https://192.168.1.1/a.png"), "/metadata" => Send("https://169.254.169.254/a.png"),
            "/six" => Send("https://[::1]/a.png"), "/name" => Send("https://printer/a.png"), "/file" => Send("file:///c:/windows/win.ini"), "/port" => Send("https://example.com:8443/a.png"), "/reserved" => Send("https://host.internal/a.png"),
            "/page" => Give("<html>"u8.ToArray(), "text/html"), "/drawing" => Give("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray(), "image/svg+xml"), "/lie" => Give("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray()),
            "/huge" => Give(new byte[10 * 1024 * 1024 + 1]), "/endless" => new(HttpStatusCode.OK) { Content = new StreamContent(new Endless()) { Headers = { { "Content-Type", "image/png" } } } }, "/plain" => Give(Png, "binary/octet-stream"), _ => new(HttpStatusCode.NotFound)
        });
        using var client = new WebPictures(web);
        async Task<bool> Works(string address)
        {
            var one = new MessagePictures(client.FetchAsync, default); var (bytes, type) = await one.GetAsync(address);
            return one.Missing == 0 && type == "image/png" && bytes.AsSpan().SequenceEqual(Png);
        }
        suite.Check(await Works("http://pictures.example.com/a.png?id=1#top") && web.Asked.Single().RequestUri!.ToString() == "https://pictures.example.com/a.png?id=1", "a picture is fetched, and always over an encrypted connection", web.Asked[0].RequestUri!.ToString());
        suite.Equal("Accept User-Agent", string.Join(" ", web.Asked[0].Headers.Select(h => h.Key).Order()), "the request carries no cookie, referrer or sign-in");
        suite.Equal("Mozilla/5.0", string.Join(" ", web.Asked[0].Headers.UserAgent), "and doesn't name Correspo or this PC");
        web.Asked.Clear(); suite.Check(await Works("https://example.com/moved") && web.Asked.All(r => r.RequestUri!.Scheme == "https"), "a redirect is followed, still encrypted");
        web.Asked.Clear(); suite.Check(!await Works("https://example.com/loop") && web.Asked.Count == 5, "but not for ever", web.Asked.Count.ToString());
        foreach (var (path, what) in new[] { ("inside", "this PC"), ("lan", "the local network"), ("metadata", "a link-local address"), ("six", "this PC by IPv6"), ("name", "a name on the local network"), ("file", "a local file"), ("port", "another port"), ("reserved", "an internal name") })
        {
            web.Asked.Clear(); suite.Check(!await Works("https://example.com/" + path) && web.Asked.Count == 1, "a redirect can't lead to " + what, string.Join(" ", web.Asked.Select(a => a.RequestUri)));
        }
        web.Asked.Clear(); bool any = false; foreach (var a in new[] { "https://127.0.0.1/a.png", "https://10.0.0.5/a.png", "https://localhost/a.png", "https://user:pass@example.com/a.png", "https://example.com:81/a.png", "ftp://example.com/a.png", "https://0x7f000001/a.png", "https://2130706433/a.png" }) any |= await Works(a);
        suite.Check(!any && web.Asked.Count == 0, "nor can the message itself", string.Join(" ", web.Asked.Select(a => a.RequestUri)));
        suite.Check(!await Works("https://example.com/page") && !await Works("https://example.com/drawing") && !await Works("https://example.com/lie"), "pages and drawings that could hold code are refused, whatever they call themselves");
        suite.Check(await Works("https://example.com/plain"), "a real picture with a vague label is fine");
        suite.Check(!await Works("https://example.com/huge") && !await Works("https://example.com/endless"), "a picture that is too large is given up");
    }
    sealed class Endless : Stream
    {
        long given;
        public override int Read(byte[] buffer, int offset, int count) { given += count; if (given > 40_000_000) throw new InvalidOperationException("read on and on"); if (given == count) Png.AsSpan(0, 8).CopyTo(buffer.AsSpan(offset)); return count; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => throw new NotSupportedException();
        public override long Position { get => given; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    static async Task Limits(Suite suite)
    {
        string[] no = ["0.0.0.0", "10.1.2.3", "100.64.0.1", "127.0.0.1", "169.254.169.254", "172.16.0.1", "172.31.255.255", "192.168.0.1", "192.0.2.1", "198.18.0.1", "203.0.113.9", "224.0.0.1", "255.255.255.255", "::", "::1", "fe80::1", "fc00::1", "fd12::1", "ff02::1", "::ffff:10.0.0.1", "::ffff:127.0.0.1", "2001:db8::1", "2002:7f00:1::1", "64:ff9b::a00:1"], yes = ["8.8.8.8", "172.32.0.1", "100.128.0.1", "2606:4700::1", "::ffff:8.8.8.8"];
        suite.Equal("", string.Join(" ", no.Where(a => WebPictures.Public(IPAddress.Parse(a))).Concat(yes.Where(a => !WebPictures.Public(IPAddress.Parse(a))))), "public and other addresses are told apart");
        // The real connection code. Every answer from the name server here is refused, so nothing is ever connected.
        var looked = new List<string>(); IPAddress[] answer = [];
        using var client = new WebPictures(WebPictures.Handler((host, _) => { looked.Add(host); return Task.FromResult(answer); }));
        foreach (var (name, addresses) in new (string, string[])[] { ("this PC", ["127.0.0.1"]), ("the local network", ["10.0.0.8"]), ("one public and one private address", ["192.0.2.1", "192.168.0.1"]), ("nothing", []) })
        {
            answer = [.. addresses.Select(IPAddress.Parse)]; string? said = null; looked.Clear();
            try { await client.FetchAsync(new("https://pictures.example.com/a.png"), default); } catch (HttpRequestException e) { said = e.Message + e.InnerException?.Message; }
            suite.Check(said?.Contains("Not a public address", StringComparison.Ordinal) == true && looked.Count == 1, "a public name that leads to " + name + " is refused before connecting", said);
        }
        looked.Clear(); try { await client.FetchAsync(new("https://pictures.example/a.png"), default); } catch (HttpRequestException) { }
        suite.Equal(0, looked.Count, "a reserved name isn't even looked up");

        int fetched = 0; var many = new MessagePictures((_, _) => { Interlocked.Increment(ref fetched); return Task.FromResult(Png); }, default);
        await Task.WhenAll(Enumerable.Range(0, 130).Select(i => many.GetAsync($"https://a.example/{i}")).Concat(Enumerable.Range(0, 20).Select(_ => many.GetAsync("https://a.example/0"))));
        suite.Equal("100 fetched, 30 missing", $"{fetched} fetched, {many.Missing} missing", "one message gets a hundred pictures at most, each fetched once");
        var big = new byte[9 * 1024 * 1024]; Png.CopyTo(big, 0); fetched = 0; var heavy = new MessagePictures((_, _) => { Interlocked.Increment(ref fetched); return Task.FromResult(big); }, default);
        for (int i = 0; i < 12; i++) await heavy.GetAsync($"https://a.example/{i}");
        suite.Check(heavy.Missing == 8 && fetched <= 6, "and no more than its share of data", $"{fetched} fetched, {heavy.Missing} missing");
    }

    /// <summary>What the owner asked for: pictures come with the message, in every place that shows one, and only junk mail waits for a question.</summary>
    static async Task Automatic(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "automatic", prefs: p => p.Theme = "Light", wrap: LikeOutlook.Around); await w.IndexedAsync();
        var main = w.Main; var asked = new List<string>(); var draw = w.Desk.Work.Pictures; w.Desk.Work.Pictures = (uri, cancel) => { lock (asked) asked.Add(uri.ToString()); return draw(uri, cancel); };
        async Task<string> Widths(Correspo.Surface.MailReaderView view) => System.Text.Json.JsonSerializer.Deserialize<string>(await view.CoreWebView2!.ExecuteScriptAsync("[...document.images].map(i=>i.complete?i.naturalWidth:-1).join()")) ?? "";
        async Task<string> Drawn(Correspo.Surface.MailReaderView view, string widths) { string now = ""; var limit = DateTime.UtcNow.AddSeconds(8 * Suite.Patience); while (DateTime.UtcNow < limit && (now = await Widths(view)) != widths) await Task.Delay(40); return now; }
        string Img(string name) => $"<p>Look</p><img src=\"https://pictures.example/{name}.png\">";

        suite.Check(w.Desk.Pref.AutoPictures, "pictures are downloaded automatically from the start");
        string old = Path.Combine(w.Profile, "older.json"); File.WriteAllText(old, "{\"Theme\":\"Dark\"}"); suite.Check(Settings.Load(old) is { AutoPictures: true, Theme: "Dark" }, "and for somebody who comes from a version without the setting");
        var requests = new List<string>(); void Note(object? s, Microsoft.Web.WebView2.Core.CoreWebView2WebResourceRequestedEventArgs e) { lock (requests) requests.Add(e.Request.Uri); }
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Comes with pictures", Img("one") + "<img src=\"http://pictures.example/two.png\">"); await w.FindAsync("Comes with pictures"); main.Reader.Body.CoreWebView2!.WebResourceRequested += Note;
        await w.ReadAsync("Comes with pictures"); string got = await Drawn(main.Reader.Body, "240,240");
        suite.Check(got == "240,240" && main.Bar("Show pictures") == null && !main.Said().Contains("picture", StringComparison.Ordinal), "an email shows its pictures when it is opened, without a line above it", $"{got}, {main.Said()}");
        lock (requests) suite.Check(requests.Count > 2 && requests.All(r => r.StartsWith(RenderedMessage.Origin + "/", StringComparison.Ordinal)), "the page still never asks for anything outside its own message", string.Join(" ", requests.Take(6)));
        main.Reader.Body.CoreWebView2!.WebResourceRequested -= Note;
        suite.Equal("https://pictures.example/one.png https://pictures.example/two.png", string.Join(" ", asked.Order()), "Correspo fetches each picture once, over an encrypted connection");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "pictures-automatic.png"));

        await Commands.RunAsync(main, MailCommand.Print, [main.Reader.Row!]); await World.UntilAsync(() => Application.Current.Windows.OfType<PrintWindow>().Any(p => p.View.Shown != null), "the print preview", 20);
        var print = Application.Current.Windows.OfType<PrintWindow>().Single(); got = await Drawn(print.View, "240,240"); suite.Equal("240,240", got, "the printed page has the pictures as well"); print.Close(); await World.SettleAsync(200);

        async Task Carry(string subject) { var inside = Reading.Letter(Mail.Leen, "Inside " + subject, new TextPart("html") { Text = Img("inside") }); var b = new BodyBuilder { HtmlBody = "<p>Forwarded</p>" }; b.Attachments.Add(new MessagePart { Message = inside, ContentDisposition = new("attachment") { FileName = "Inside.eml" } }); await w.PostAsync(Reading.Letter(Mail.Tom, subject, b.ToMessageBody())); }
        static bool Blocked(PreviewWindow p) => World.All<TextBlock>(p).Any(t => t.IsVisible && t.Text == "1 remote picture blocked.");
        await Carry("Carries pictures"); await w.ReadAsync("Carries pictures"); await main.Reader.Files.OpenAsync(main.Reader.Files.Items.Single()); var outer = await Reading.PreviewAsync();
        got = await Drawn(World.All<Correspo.Surface.MailReaderView>(outer).Single(), "240"); suite.Check(got == "240" && !Blocked(outer), "so does an email that is attached to another one", got); outer.Close(); await World.SettleAsync(200);

        // In a reply. The draft keeps the addresses, letter for letter, and only the screen has the pictures.
        const string Odd = "https://pictures.example/a%2Fb%20c.png?w=1&h=2";
        async Task<string> Written(ComposeView v, string widths) { string now = ""; var limit = DateTime.UtcNow.AddSeconds(8 * Suite.Patience); while (DateTime.UtcNow < limit && (now = await v.Editor.EvalAsync("[...document.images].filter(i => !i.closest('[data-signature]')).map(i => i.complete ? i.naturalWidth : -1).join()")) != widths) await Task.Delay(40); return now; }
        async Task<ComposeView> Answer(string subject, MailCommand how = MailCommand.Reply) { var before = main.Compose; var row = await w.FindAsync(subject); await Commands.RunAsync(main, how, [row.Row]); return await main.ComposerAsync(before); }
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Quoted pictures", Img("five") + $"<img src=\"{Odd.Replace("&", "&amp;")}\"><img src=\"http://pictures.example/six.png\"><table><tr><td style=\"background-image:url('https://pictures.example/seven.png')\">Cell</td></tr></table>"); lock (asked) asked.Clear();
        var reply = await Answer("Quoted pictures"); reply.Editor.CoreWebView2!.WebResourceRequested += Note; lock (requests) requests.Clear();
        got = await Written(reply, "240,240,240"); suite.Equal("240,240,240", got, "a reply shows the pictures of the email it quotes");
        lock (asked) suite.Check(asked.Contains(new Uri(Odd).ToString()) && asked.All(a => a.StartsWith("https://pictures.example/", StringComparison.Ordinal)), "each is fetched from exactly the address in the email", string.Join(" ", asked));
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "pictures-reply.png"));
        bool Whole(string html) => html.Contains("https://pictures.example/five.png", StringComparison.Ordinal) && System.Net.WebUtility.HtmlDecode(html).Contains(Odd, StringComparison.Ordinal) && html.Contains("http://pictures.example/six.png", StringComparison.Ordinal) && !html.Contains("correspo.invalid", StringComparison.Ordinal) && !html.Contains("web:", StringComparison.Ordinal) && !html.Contains("web%3A", StringComparison.OrdinalIgnoreCase);
        string shown = await reply.Editor.HtmlAsync(); suite.Check(Whole(shown), "the text of the reply still names the original addresses", shown);
        string seenBefore = await reply.Editor.ScriptAsync("[...document.images].filter(i => !i.closest('[data-signature]'))[1].src"); await reply.Editor.FocusAsync(true);
        await reply.Editor.PasteAsync(new Correspo.Surface.MailEditorView.Pasted($"<p>Again <img src=\"{seenBefore}\"></p>", "Again"), textOnly: false); got = await Written(reply, "240,240,240,240"); shown = await reply.Editor.HtmlAsync();
        suite.Check(got == "240,240,240,240" && Whole(shown) && System.Net.WebUtility.HtmlDecode(shown).Split(Odd).Length == 3, "a picture copied inside the draft stays that picture", $"{got} {shown}");
        await reply.SaveAsync(); suite.Check(Whole(reply.Draft!.Html), "and so does the saved draft", reply.Draft.Html);
        lock (requests) suite.Check(requests.All(r => r.Contains(".correspo.invalid/", StringComparison.Ordinal)), "the page being written never asks for anything outside itself", string.Join(" ", requests.Take(6)));
        reply.Editor.CoreWebView2!.WebResourceRequested -= Note; w.Desk.Pref.AutoPictures = false; lock (asked) asked.Clear();
        reply = await Answer("Quoted pictures", MailCommand.Forward); got = await Written(reply, "16,16,16"); suite.Check(got == "16,16,16" && asked.Count == 0, "with automatic pictures off they are grey squares, and nothing is fetched", $"{got}, {string.Join(" ", asked)}");
        w.Desk.Pref.AutoPictures = true;

        // Junk mail
        await w.DeliverAsync(Mail.Leen, Mail.Sam, "Junk with a picture", Img("junk")); await Carry("Junk that carries one");
        await Commands.RunAsync(main, MailCommand.Junk, [(await w.FindAsync("Junk with a picture")).Row]); await Commands.RunAsync(main, MailCommand.Junk, [(await w.FindAsync("Junk that carries one")).Row]); await World.SettleAsync(400); lock (asked) asked.Clear();
        var junk = w.Desk.Work.Folder(Mail.Sam, FolderKind.Junk)!; await main.NavigateAsync(new Place(ListScope.Folder(junk.Account, junk.Id))); await World.UntilAsync(() => main.Rows.Count(r => r.Header.Subject.StartsWith("Junk ", StringComparison.Ordinal)) == 2, "the junk mail");
        await main.OpenAsync(main.Row(h => h.Subject == "Junk with a picture", "it")); await World.SettleAsync(500);
        suite.Check(asked.Count == 0 && main.Bar("Show pictures") != null && main.Bar("Always from this sender") == null && main.Said().Contains("In junk mail, pictures load only when you ask.", StringComparison.Ordinal), "junk mail loads nothing by itself, says why, and offers no exception for a sender anybody can pretend to be", $"{asked.Count} asked, {main.Said()}");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "pictures-junk.png"));
        await main.OpenAsync(main.Row(h => h.Subject == "Junk that carries one", "it")); await main.Reader.Files.OpenAsync(main.Reader.Files.Items.Single()); outer = await Reading.PreviewAsync(); await World.SettleAsync(300);
        suite.Check(asked.Count == 0 && Blocked(outer), "neither does an email attached to junk mail", string.Join(" ", asked)); outer.Close();
        await main.OpenAsync(main.Row(h => h.Subject == "Junk with a picture", "it")); var held = main.Compose; await Commands.RunAsync(main, MailCommand.Forward, [main.Reader.Row!]); var warned = await main.ComposerAsync(held); got = await Written(warned, "16");
        suite.Check(got == "16" && asked.Count == 0, "nor does forwarding junk mail", $"{got}, {string.Join(" ", asked)}"); await main.NavigateAsync(new Place(ListScope.Latest));

        // The switch
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "After the switch", Img("three")); await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Before the switch", Img("four")); await w.FindAsync("After the switch");
        await w.ReadAsync("Before the switch"); await Drawn(main.Reader.Body, "240"); lock (asked) asked.Clear();
        var p = await w.OpenPreferencesAsync("Reading"); var box = World.ById<CheckBox>(p, "Reading.Pictures"); var none = World.All<TextBlock>(p).First(t => t.Text.StartsWith("Correspo asks before it loads pictures.", StringComparison.Ordinal));
        suite.Check(box.IsChecked == true && !none.IsVisible, "Preferences has the switch, on, and leaves the list of senders out while it has no use"); await World.ShotAsync(p, Path.Combine(suite.Evidence, "pictures-preference-on.png"));
        PreferencesDriver.Pick(p, "Reading.Pictures"); await World.SettleAsync(60); suite.Check(none.IsVisible, "turning it off brings that list"); await World.ShotAsync(p, Path.Combine(suite.Evidence, "pictures-preference-off.png"));
        await p.CloseAsync("Save"); await World.SettleAsync(300);
        got = await Widths(main.Reader.Body); await w.ReadAsync("After the switch"); await World.SettleAsync(400);
        suite.Check(got == "240" && asked.Count == 0 && main.Bar("Show pictures") != null, "with it off the next email asks first", $"{got}, {string.Join(" ", asked)}, {main.Said()}");
        p = await w.OpenPreferencesAsync("Reading"); PreferencesDriver.Pick(p, "Reading.Pictures"); await p.CloseAsync("Save"); got = await Drawn(main.Reader.Body, "240");
        suite.Check(got == "240" && main.Bar("Show pictures") == null, "and turning it on again shows the pictures of the email that is open", $"{got}, {main.Said()}");
        w.Desk.Work.Pictures = draw;
    }

    static async Task Pictures(Suite suite, World w)
    {
        var main = w.Main; var asked = new List<string>(); var draw = w.Desk.Work.Pictures; bool down = true;
        w.Desk.Work.Pictures = (uri, cancel) => { lock (asked) asked.Add(uri.ToString()); return down && uri.Host == "broken.example" ? throw new HttpRequestException("down") : draw(uri, cancel); };
        async Task<string> Widths() => System.Text.Json.JsonSerializer.Deserialize<string>(await main.Reader.Body.CoreWebView2!.ExecuteScriptAsync("[...document.images].map(i=>i.complete?i.naturalWidth:-1).join()")) ?? "";
        async Task Drawn(string widths) { string now = ""; var limit = DateTime.UtcNow.AddSeconds(8 * Suite.Patience); while (DateTime.UtcNow < limit && (now = await Widths()) != widths) await Task.Delay(40); if (now != widths) throw new TimeoutException($"Pictures {now}, not {widths}"); }
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Two pictures", "<p>Look</p><img src=\"https://pictures.example/one.png\"><img src=\"http://pictures.example/two.png\"><img src=\"https://pictures.example/one.png\">");
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Another picture", "<p>Look too</p><img src=\"https://pictures.example/three.png\">");
        await w.DeliverAsync(Mail.Dana, Mail.Sam, "One is broken", "<p>Half</p><img src=\"https://pictures.example/four.png\"><img src=\"https://broken.example/five.png\">");
        await w.ReadAsync("Two pictures"); await World.SettleAsync(300); await w.LooksAsync(main, suite, "pictures-blocked"); await w.Desk.Work.Mailbox.SyncAsync(default); await World.SettleAsync(200);
        suite.Check(asked.Count == 0 && main.Said().Contains("3 remote pictures from pictures.example blocked", StringComparison.Ordinal), "opening, restyling and refreshing a message fetches nothing", string.Join(" ", asked));
        var requests = new List<string>(); void Note(object? s, Microsoft.Web.WebView2.Core.CoreWebView2WebResourceRequestedEventArgs e) { lock (requests) requests.Add(e.Request.Uri); }
        main.Reader.Body.CoreWebView2!.WebResourceRequested += Note;
        World.Click(main.Bar("Show pictures")!); await Drawn("240,240,240");
        suite.Check(true, "Show pictures really shows them");
        suite.Equal("https://pictures.example/one.png https://pictures.example/two.png", string.Join(" ", asked.Order()), "it asks for this message's pictures, each once and encrypted");
        suite.Check(!main.Said().Contains("picture", StringComparison.Ordinal), "and the question goes away", main.Said());
        lock (requests) suite.Check(requests.Count > 2 && requests.All(r => r.StartsWith(RenderedMessage.Origin + "/", StringComparison.Ordinal)), "the page itself never asked for anything outside its own message", string.Join(" ", requests.Take(6)));
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "pictures-shown.png"));
        w.Desk.Pref.DarkMessages = true; w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(500); await Drawn("240,240,240"); await w.Desk.Work.Mailbox.SyncAsync(default);
        suite.Equal(2, asked.Count, "a new look or a refresh doesn't fetch them again"); w.Desk.Pref.DarkMessages = false; w.Desk.Pref.Theme = "Light"; w.Desk.Restyle();
        await w.ReadAsync("Another picture"); await World.SettleAsync(300);
        suite.Check(asked.Count == 2 && main.Bar("Show pictures") != null, "the next message asks for itself");
        await w.ReadAsync("Two pictures"); await World.SettleAsync(200); suite.Check(asked.Count == 2 && main.Bar("Show pictures") != null, "and so does the first when it is opened again");

        await w.ReadAsync("One is broken"); World.Click(main.Bar("Show pictures")!); await Drawn("240,16"); await World.UntilAsync(() => main.Bar("Try again") != null, "the note about the missing picture");
        suite.Check(main.Said().Contains("1 picture could not be loaded.", StringComparison.Ordinal), "a picture that fails is a grey square and is counted", main.Said());
        await w.LooksAsync(main, suite, "pictures-missing");
        down = false; World.Click(main.Bar("Try again")!); await Drawn("240,240"); suite.Check(main.Bar("Try again") == null, "trying again can bring it back");
        bool refused = false; try { await draw(new("https://192.0.2.1/a.png"), default); } catch (MailException) { refused = true; }
        suite.Check(refused, "the practice mailbox has no pictures for addresses that could be real");
        main.Reader.Body.CoreWebView2!.WebResourceRequested -= Note;
    }

    static async Task Senders(Suite suite, World w)
    {
        var main = w.Main; int asked = 0; var draw = w.Desk.Work.Pictures; w.Desk.Work.Pictures = (uri, cancel) => { Interlocked.Increment(ref asked); return draw(uri, cancel); };
        const string html = "<p>Offers</p><img src=\"https://offers.example/a.png\">";
        await w.DeliverAsync(Mail.Tom, Mail.Sam, "Nameless one", html); await w.DeliverAsync(Mail.Priya, Mail.Sam, "Nameless two", html); await w.DeliverAsync(Mail.Leen, Mail.Sam, "Trusted one", html); await w.DeliverAsync(Mail.Leen, Mail.Sam, "Trusted two", html);
        await w.ReadAsync("Nameless one");
        suite.Check(main.Bar("Show pictures") != null && main.Bar("Always from this sender") == null, "a sender without an address can't be trusted for good");
        w.Desk.Pref.TrustedImages.Add(""); await w.ReadAsync("Nameless two"); await World.SettleAsync(200);
        suite.Check(asked == 0 && main.Bar("Show pictures") != null, "and an empty entry from before trusts nobody");
        w.Desk.SavePreferences(); suite.Equal(0, Settings.Load(Path.Combine(w.Profile, "settings.json")).TrustedImages.Count(string.IsNullOrWhiteSpace), "it is dropped at the next start"); w.Desk.Pref.TrustedImages.Clear();
        await w.ReadAsync("Trusted one"); World.Click(main.Bar("Always from this sender")!); await World.UntilAsync(() => asked == 1, "the picture");
        await w.ReadAsync("Trusted two"); await World.UntilAsync(() => asked == 2, "the picture of the next message");
        suite.Check(main.Bar("Show pictures") == null && w.Desk.Pref.TrustedImages.SequenceEqual([Mail.Leen]), "a trusted sender's next message shows its pictures straight away");
    }

    static async Task Receipts(Suite suite, World w)
    {
        var main = w.Main; List<string> Told() => [.. w.Service.Inspect(Mail.Marcus).Select(i => Mail.Parse(i.Mime).Subject ?? "").Where(s => s.StartsWith("Read:", StringComparison.Ordinal) || s.StartsWith("Not read:", StringComparison.Ordinal))];
        async Task Ask(string subject) { var m = Reading.Letter(Mail.Marcus, subject); m.Headers.Add("Disposition-Notification-To", Mail.Marcus); await w.PostAsync(m); }
        bool Unread(string subject) => w.Received(Mail.Sam, subject).Single().Item.Unread;
        async Task Mark(string subject) { await main.OpenAsync(await w.FindAsync("Trusted two")); await World.UntilAsync(() => !Unread(subject), subject + " to be read"); await World.SettleAsync(300); }
        foreach (var s in new[] { "Asks one", "Asks two", "Asks three", "Asks four", "Asks five", "Asks six" }) await Ask(s);

        await w.ReadAsync("Asks one"); suite.Check(main.Said().Contains("The sender asked to know when you read this.", StringComparison.Ordinal) && main.Bar("Send receipt") != null && main.Bar("Don't send") != null, "a request for a read receipt is shown with a choice", main.Said());
        await w.LooksAsync(main, suite, "receipt-asked"); await Mark("Asks one"); suite.Equal(0, Told().Count, "reading the message tells the sender nothing");
        await w.ReadAsync("Asks one"); World.Click(main.Bar("Send receipt")!); await World.UntilAsync(() => Told().Count == 1 && main.Bar("Send receipt") == null, "the receipt");
        suite.Equal("Read: Asks one", Told().Single(), "Send receipt sends exactly one, and the question goes away");
        await w.ReadAsync("Asks two"); World.Click(main.Bar("Don't send")!); await World.UntilAsync(() => main.Bar("Don't send") == null, "the answer"); await Mark("Asks two"); await w.ReadAsync("Asks two"); await World.SettleAsync(200);
        suite.Check(Told().Count == 1 && main.Bar("Send receipt") == null, "Don't send is final");
        var doomed = await w.FindAsync("Asks three"); Dialog.Answer = (_, _) => 0; try { await Commands.RunAsync(main, MailCommand.DeletePermanently, [doomed.Row]); } finally { Dialog.Answer = null; }
        await World.SettleAsync(300); suite.Check(Told().Count == 1 && w.Received(Mail.Sam, "Asks three").Count == 0, "deleting unread mail for good tells the sender nothing");

        w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); var p = await w.OpenPreferencesAsync("Reading"); await World.SettleAsync(200); await World.ShotAsync(p, Path.Combine(suite.Evidence, "receipt-preference-dark.png")); await p.CloseAsync("Cancel");
        w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); p = await w.OpenPreferencesAsync("Reading"); suite.Check(World.ById<RadioButton>(p, "Reading.ReceiptAsk").IsChecked == true, "asking is the default");
        await World.ShotAsync(p, Path.Combine(suite.Evidence, "receipt-preference-light.png"));
        PreferencesDriver.Pick(p, "Reading.ReceiptNever"); await p.CloseAsync("Save"); suite.Equal(ReadReceipts.Never, w.Desk.Pref.ReadReceipts, "the preference is kept");
        await w.ReadAsync("Asks four"); await World.SettleAsync(100); suite.Check(main.Bar("Send receipt") == null, "with Never there is no question"); await Mark("Asks four"); suite.Equal(1, Told().Count, "and no receipt");
        w.Desk.Pref.ReadReceipts = ReadReceipts.Always; await w.ReadAsync("Asks five"); suite.Equal(1, Told().Count, "with Always nothing goes while the message is unread"); await Mark("Asks five"); await World.UntilAsync(() => Told().Count == 2, "the automatic receipt");
        suite.Check(Told().Contains("Read: Asks five"), "and one goes when it is marked as read");

        w.Desk.Pref.ReadReceipts = ReadReceipts.Ask; w.Service.Faults.ReadOnly = true; await w.ReadAsync("Asks six");
        suite.Check(main.Bar("Send receipt") == null && main.Said().Contains("read-only", StringComparison.Ordinal), "a read-only mailbox shows the request, sends nothing and says why", main.Said());
        await w.Desk.AnswerReceiptAsync(main.Reader.Row!, true); suite.Check(Told().Count == 2 && main.StatusText.Contains("read-only", StringComparison.OrdinalIgnoreCase), "and refuses to send one", main.StatusText); w.Service.Faults.Clear();
    }
}
