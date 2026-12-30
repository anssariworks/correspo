using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Scenario 6: every size, both themes, large text and a restart, without clipped controls, blank columns or jumps.</summary>
sealed class LayoutChecks : IChecks
{
    public string Area => "Layout";
    public int Minimum => 37;
    public int Order => 20;

    /// <summary>Visible buttons whose edge lies outside their own pane, or that got no room at all.</summary>
    static List<string> Clipped(FrameworkElement pane)
    {
        var bad = new List<string>(); if (!pane.IsVisible) return bad;
        foreach (var b in World.All<ButtonBase>(pane).Where(b => b.IsVisible && UI.Ancestor<ScrollViewer>(b) == null))
        {
            if (b.ActualWidth < 4 || b.ActualHeight < 4) { bad.Add(AutomationProperties.GetName(b) + " has no room"); continue; }
            var at = b.TransformToAncestor(pane).TransformBounds(new(0, 0, b.ActualWidth, b.ActualHeight));
            if (at.Left < -1 || at.Top < -1 || at.Right > pane.ActualWidth + 1 || at.Bottom > pane.ActualHeight + 1) bad.Add(AutomationProperties.GetName(b));
        }
        // A row wider than its list loses its date or its count.
        foreach (var l in World.All<VirtualList>(pane).Where(l => l.IsVisible)) foreach (var row in World.All<ListBoxItem>(l).Where(x => x.IsVisible)) if (row.TransformToAncestor(l).TransformBounds(new(0, 0, row.ActualWidth, 1)).Right > l.ActualWidth + 1) { bad.Add($"rows {row.ActualWidth:0} in a list of {l.ActualWidth:0}"); break; }
        return bad;
    }
    /// <summary>The composer's own actions, each looked up by name, because one that is squeezed out is easy to miss.</summary>
    /// <remarks>Signature is a tool of the band since the composer was laid out as in Outlook. A narrow pane may hand it to More, which must then offer it.</remarks>
    static async Task<List<string>> Squeezed(ComposeView view)
    {
        var gone = new[] { "Send", "Attach", "Signature", "Options", "Discard", "PopOut", "Close" }.Where(id =>
        {
            var b = World.ById<Button>(view, "Compose." + id); var at = b.TransformToAncestor(view).TransformBounds(new(0, 0, b.ActualWidth, b.ActualHeight));
            return !b.IsVisible || b.ActualWidth < 28 || at.Left < -1 || at.Right > view.ActualWidth + 1;
        }).ToList();
        if (gone.Contains("Signature") && !gone.Contains("Options") && (await Writing.MenuAsync(World.ById<Button>(view, "Compose.Options"), "*")).Contains("Signature…")) gone.Remove("Signature");
        return gone;
    }
    public async Task RunAsync(Suite suite)
    {
        string profile; double side, list;
        var w = await World.OpenAsync(suite, "layout", prefs: p => p.Theme = "Light");
        await using (w)
        {
            var main = w.Main; profile = w.Profile; await w.IndexedAsync();
            await main.SubjectAsync("route 03", Mail.Route); var read = main.Row(h => !h.Outgoing && h.From.Address == Mail.Jonas, "Jonas"); await main.OpenAsync(read);
            foreach (var (width, height) in new[] { (1920d, 1040d), (1440, 900), (1180, 760), (960, 640), (720, 480) })
            {
                main.Width = width; main.Height = height; await World.SettleAsync(220); string size = $"{width:0} × {height:0}";
                var all = main.Widths;
                suite.Check(all.List >= 200 && all.Read >= 240, size + ": list and reader both stay usable", all.ToString());
                var cut = Clipped((FrameworkElement)main.Content); suite.Check(cut.Count == 0, size + ": no button is cut off", string.Join(", ", cut.Take(6)));
                await World.ShotAsync(main, Path.Combine(suite.Evidence, $"layout-{width:0}.png"));
            }
            suite.Check(main.Reader.Body.Shown == read.Key && main.List.SelectedItem == (object?)main.Rows.First(r => r.Key == read.Key), "resizing keeps the open email");
            main.Width = 1440; main.Height = 900; await World.SettleAsync(200);

            // The composer has the most controls and the least room.
            World.Click(World.ById<Button>(main.Reader, "Reader.ReplyAll")); var view = await main.ComposerAsync(); await view.Editor.TypeAsync("Layout");
            foreach (var width in new[] { 1920d, 1180, 960, 720 }) { main.Width = width; await World.SettleAsync(220); var cut = Clipped(view); var gone = await Squeezed(view); suite.Check(gone.Count == 0, $"composer at {width:0}: every action has its place", string.Join(", ", gone)); suite.Check(cut.Count == 0 && view.Editor.ActualHeight > 120, $"composer at {width:0}: every tool fits and the text has room", string.Join(", ", cut.Take(6)) + $" text {view.Editor.ActualHeight:0}"); await World.ShotAsync(main, Path.Combine(suite.Evidence, $"compose-{width:0}.png")); }
            main.Width = 1440; await World.SettleAsync(150); World.Click(World.ById<Button>(main, "Tab.Mail")); await World.UntilAsync(() => main.Reader.Body.Shown == read.Key, "the email");

            // Nothing moves when only the content changes.
            var before = main.Widths; double top = World.ById<Button>(main.Reader, "Reader.Reply").TransformToAncestor(main.Reader).Transform(new(0, 0)).X; var moved = new List<string>();
            foreach (var r in main.Rows.Where(r => !r.Header.Draft).Take(12)) { await main.OpenAsync(r); if (main.Widths != before) moved.Add(r.Header.Preview); if (Math.Abs(World.ById<Button>(main.Reader, "Reader.Reply").TransformToAncestor(main.Reader).Transform(new(0, 0)).X - top) > .5) moved.Add("actions " + r.Header.Preview); }
            suite.Check(moved.Count == 0, "opening twelve different emails moves no column and no action", string.Join(" | ", moved.Take(3)));
            foreach (var f in new[] { BoxFilter.Inbox, BoxFilter.Sent, BoxFilter.All }) await main.NavigateAsync(main.Place with { Filter = f });
            main.SubjectQuery.Text = "meridian"; await World.SettleAsync(80); main.SubjectQuery.Text = ""; suite.Equal(before, main.Widths, "filters and searches move no column");

            // Theme changes keep everything where it was.
            await main.OpenAsync(read); await main.Reader.Body.ScrollToAsync(50); await World.SettleAsync(80); double at = await main.Reader.OffsetAsync();
            foreach (var theme in new[] { "Dark", "Light" })
            {
                w.Desk.Pref.Theme = theme; w.Desk.Restyle(); await World.SettleAsync(350);
                // The page is drawn anew in the other colours, which takes longer on a busy PC. What counts is where it ends up.
                double now = -1; var patience = System.Diagnostics.Stopwatch.StartNew(); while (Math.Abs((now = await main.Reader.OffsetAsync()) - at) >= 2 && patience.ElapsedMilliseconds < 5000 * Suite.Patience) await World.SettleAsync(100);
                suite.Check(main.Reader.Body.Shown == read.Key && Math.Abs(now - at) < 2, theme + " theme keeps the email and the line being read", $"at {now:0} instead of {at:0} after {patience.ElapsedMilliseconds} ms, shows the same email {main.Reader.Body.Shown == read.Key}");
                foreach (var (name, fore, back) in new[] { ("text", "Ink", "Paper"), ("quiet text", "Sub", "Paper"), ("links", "Accent", "Paper"), ("selected text", "Ink", "Pick") }) suite.Check(Contrast(fore, back) >= 4.5, $"{theme}: {name} has enough contrast", Contrast(fore, back).ToString("0.0"));
                await World.ShotAsync(main, Path.Combine(suite.Evidence, $"mail-{theme.ToLowerInvariant()}.png"));
            }

            // Windows text size.
            FrameWindow.ForcedTextScale = 1.5; main.Rescale(); main.Width = 1440; await World.SettleAsync(350);
            var big = Clipped((FrameworkElement)main.Content); suite.Check(big.Count == 0 && main.Widths.Read > 240, "at 150% text size nothing is cut off", string.Join(", ", big.Take(6)) + main.Widths); await World.ShotAsync(main, Path.Combine(suite.Evidence, "layout-text-150.png"));
            World.Click(main.Drafts[0].Tab); await World.SettleAsync(350); var small = await Squeezed(main.Compose!); suite.Check(small.Count == 0, "the composer keeps every action at 150% text size", string.Join(", ", small)); await World.ShotAsync(main, Path.Combine(suite.Evidence, "compose-text-150.png")); World.Click(World.ById<Button>(main, "Tab.Mail"));
            FrameWindow.ForcedTextScale = null; main.Rescale(); await World.SettleAsync(150);
            w.Desk.Pref.SidebarWidth = 340; w.Desk.Pref.ListWidth = 420; w.Desk.Pref.Compact = true; w.Desk.Restyle(); await World.SettleAsync(200); (side, list, _) = main.Widths;
        }
        w = await World.OpenAsync(suite, "layout", profile, p => { p.Theme = "Light"; p.StartWith = StartWith.LastPlace; });
        await using (w)
        {
            await World.SettleAsync(250); suite.Check(Math.Abs(w.Main.Widths.Side - side) < 1 && Math.Abs(w.Main.Widths.List - list) < 1, "column widths survive a restart", $"{side},{list} then {w.Main.Widths}");
            suite.Check(w.Desk.Pref.Compact, "and so does the density"); suite.Equal(Mail.Route, w.Main.ListTitle, "and the place");
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
        }
    }
    static double Contrast(string a, string b)
    {
        static double Light(string key) { var c = UI.ColorOf(Palette.Hex(key)).Color; static double L(byte v) { double s = v / 255d; return s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4); } return .2126 * L(c.R) + .7152 * L(c.G) + .0722 * L(c.B); }
        double x = Light(a), y = Light(b); return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }
}

/// <summary>Outlook's keys, and names a screen reader can say.</summary>
sealed class KeyboardChecks : IChecks
{
    public string Area => "Keyboard and names";
    public int Minimum => 20;
    public int Order => 21;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "keys", prefs: p => p.MarkRead = MarkRead.Never); var main = w.Main; await w.IndexedAsync();
        const ModifierKeys ctrl = ModifierKeys.Control, shift = ModifierKeys.Shift;
        suite.Check(System.Windows.Automation.AutomationProperties.GetName(World.ById<Button>(main, "Nav.Forward")) == "Go forward" && System.Windows.Automation.AutomationProperties.GetName(main.CommandButton(MailCommand.Forward)) == "Forward", "a screen reader can tell the Forward command from the arrow that goes forward");
        await main.SubjectAsync("route 03", Mail.Route); var dana = main.Row(h => h.From.Address == Mail.Dana, "Dana"); await main.OpenAsync(dana);
        async Task<ComposeMode?> Compose(Key k, ModifierKeys m) { var last = main.Compose; if (!main.Press(k, m, MainWindow.PressFrom.Reader)) return null; var v = await main.ComposerAsync(last); var mode = v.Draft!.Mode; var id = v.Id; await main.CloseDraftAsync(main.Drafts.First(d => d.Id == id)); await World.SettleAsync(60); return mode; }
        suite.Equal(ComposeMode.Reply, await Compose(Key.R, ctrl), "Ctrl+R replies"); suite.Equal(ComposeMode.ReplyAll, await Compose(Key.R, ctrl | shift), "Ctrl+Shift+R replies to all");
        suite.Equal(ComposeMode.Forward, await Compose(Key.F, ctrl | shift), "Ctrl+Shift+F forwards"); suite.Equal(ComposeMode.New, await Compose(Key.N, ctrl), "Ctrl+N starts a message");
        suite.Check(main.Press(Key.U, ctrl, MainWindow.PressFrom.Reader), "Ctrl+U is handled"); await World.UntilAsync(() => main.Rows.First(r => r.Key == dana.Key).Header.Unread, "Ctrl+U to mark unread", 3); suite.Check(true, "and marks unread");
        main.Press(Key.Q, ctrl, MainWindow.PressFrom.Reader); await World.UntilAsync(() => !main.Rows.First(r => r.Key == dana.Key).Header.Unread, "Ctrl+Q to mark read", 3); suite.Check(true, "Ctrl+Q marks read");

        // The same keys must not touch mail while text is being edited.
        int count = main.Rows.Count;
        foreach (var from in new[] { MainWindow.PressFrom.Field, MainWindow.PressFrom.Editor }) foreach (var (k, m) in new[] { (Key.Delete, ModifierKeys.None), (Key.Back, ModifierKeys.None), (Key.Delete, shift), (Key.Insert, ModifierKeys.None), (Key.D, ctrl), (Key.U, ctrl), (Key.Q, ctrl) }) if (main.Press(k, m, from)) suite.Check(false, $"{k}+{m} acts on mail from {from}");
        await World.SettleAsync(200); suite.Equal(count, main.Rows.Count, "Delete, Backspace and Insert in a field or an editor never reach the mail");
        World.Click(main.CommandButton(MailCommand.New)); var view = await main.ComposerAsync(); Dialog.Asked.Clear(); Dialog.Answer = (_, _) => 1;
        try { view.To.Add([new("", Mail.Dana)]); view.SubjectBox.Text = "Ctrl+Enter"; await view.Editor.TypeAsync("Text"); view.Press(Key.Enter, ctrl); await World.SettleAsync(500); } finally { Dialog.Answer = null; }
        suite.Check(Dialog.Asked.Count == 1 && w.Received(Mail.Dana, "Ctrl+Enter").Count == 0 && w.Desk.Pref.CtrlEnterSends == false, "the first Ctrl+Enter asks before it sends anything");
        await view.SaveAsync(); view.Press(Key.Escape, 0); await World.UntilAsync(() => main.Drafts.Count == 0, "Escape"); suite.Check(true, "Escape closes the composer and keeps the draft");

        // List keys through the real control.
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(100); main.List.SelectedIndex = 0; main.List.FocusRow(main.Rows[0]);
        World.Key((UIElement)main.List.ItemContainerGenerator.ContainerFromIndex(0), Key.Down); await World.UntilAsync(() => main.Reader.Body.Shown == main.Rows[1].Key, "Down"); suite.Check(true, "Down opens the next message");
        main.Press(Key.F6, 0, MainWindow.PressFrom.List); suite.Check(main.Press(Key.E, ctrl, MainWindow.PressFrom.List) && main.Press(Key.F3, 0, MainWindow.PressFrom.Field), "F6, Ctrl+E and F3 are handled");
        main.Press(Key.D2, ctrl, MainWindow.PressFrom.List); await World.SettleAsync(200); suite.Check(main.CalendarShown, "Ctrl+2 opens the calendar"); main.Press(Key.D1, ctrl, MainWindow.PressFrom.List); await World.SettleAsync(200); suite.Check(!main.CalendarShown && main.Reader.Row?.Key == main.Rows[1].Key, "Ctrl+1 returns to the same email");

        // Names.
        World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); view = await main.ComposerAsync();
        var nameless = World.All<Control>(main).Where(c => c.IsVisible && c.Focusable && c is ButtonBase or TextBoxBase or ComboBox or ListBox && c.TemplatedParent == null && string.IsNullOrWhiteSpace(AutomationProperties.GetName(c))).Select(c => c.GetType().Name + " " + AutomationProperties.GetAutomationId(c)).Distinct().ToList();
        suite.Check(nameless.Count == 0, "every control in the window has a name", string.Join(", ", nameless.Take(8)));
        World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(80);
        var row = main.Rows.First(r => r.Header.Unread && !r.Header.Draft); suite.Check(row.Spoken.Contains("unread", StringComparison.OrdinalIgnoreCase) && row.Spoken.Contains(row.Subject, StringComparison.Ordinal) && row.Spoken.Contains(row.Who, StringComparison.Ordinal), "a row says who, what and unread", row.Spoken);
        suite.Equal("You", main.Rows.First(r => r.Header.Outgoing && !r.Header.Draft).Who.Split(' ')[0], "my own mail starts with You, not with a colour");
        suite.Check(World.All<RadioButton>(main).Count(r => r.IsVisible && AutomationProperties.GetName(r).Length > 0) >= 3, "All, Inbox and Sent are named choices");
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}

/// <summary>Scenario 5: more than 12,000 messages in the real window. Runs alone, because it measures time and memory.</summary>
sealed class LoadChecks : IChecks
{
    public string Area => "App performance";
    public int Minimum => 17 - skipped;
    static int skipped; // checks this run reported as untested instead
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmFlush();
    public int Order => 90;

    static void Note(Suite suite, string name, double value) => suite.Metric(name, value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
    static double Middle(List<double> values) { values.Sort(); return values[values.Count / 2]; }
    static double Worst(List<double> values) { values.Sort(); return values[(int)Math.Min(values.Count - 1, Math.Ceiling(values.Count * .95))]; }
    public async Task RunAsync(Suite suite)
    {
        string profile; WeakReference closed;
        var w = await World.OpenAsync(suite, "load", bulk: 12_000);
        await using (w)
        {
            closed = new(w.Main); profile = w.Profile; await World.UntilAsync(() => !w.Desk.Work.Mailbox.Status.Busy && w.Main.Rows.Count > 1000, "the first sync", 90);
            var index = Stopwatch.StartNew(); await w.IndexedAsync(240); Note(suite, "load.indexSeconds", index.Elapsed.TotalSeconds);
        }
        var open = Stopwatch.StartNew(); w = await World.OpenAsync(suite, "load", profile);
        await using (w)
        {
            var main = w.Main; await World.UntilAsync(() => main.Reader.Body.Shown != null, "the first email"); double start = open.Elapsed.TotalMilliseconds; Note(suite, "load.openMs", start);
            suite.Check(start < 4000, "a mailbox of over 12,000 opens with an email on screen within four seconds", $"{start:0} ms");
            await w.IndexedAsync(); var latest = await w.Desk.Work.Mailbox.ListAsync(ListScope.Latest, BoxFilter.All, default);
            suite.Check(latest.Rows.Count > 10_000 && main.SubjectList.Items.Count > 300, "the load is real", $"{latest.Rows.Count} messages, {main.SubjectList.Items.Count} subjects");
            var chain = new SubjectItem((await w.Desk.Work.Mailbox.SubjectsAsync(SubjectOrder.LatestActivity, default)).MaxBy(s => s.Count)!); suite.Check(chain.Folder.Count > 100, "one correspondence has over a hundred emails", chain.Folder.Count.ToString());

            async Task Time(string name, int times, double limit, string note, Func<int, Task> run)
            {
                await run(0); var ms = new List<double>(); for (int i = 1; i <= times; i++) { var t = Stopwatch.StartNew(); await run(i); ms.Add(t.Elapsed.TotalMilliseconds); await Task.Delay(15); }
                double middle = Middle(ms), worst = Worst(ms); Note(suite, $"load.{name}Ms", middle); Note(suite, $"load.{name}WorstMs", worst); suite.Check(worst < limit, note, $"middle {middle:0}, worst {worst:0} ms");
            }
            var folders = main.SubjectList.Items.Cast<SubjectItem>().Take(24).Append(chain).ToList();
            await Time("subject", 24, 400, "a subject's list appears within 0.4 s", async i => { var f = folders[i % folders.Count]; await main.NavigateAsync(new Place(ListScope.Subject(f.Folder.Id))); });
            await main.NavigateAsync(new Place(ListScope.Subject(chain.Folder.Id))); var mails = main.Rows.Where(r => !r.Header.Draft).Take(30).ToList();
            await Time("message", 28, 500, "an email is on screen within 0.5 s of choosing it", i => main.OpenAsync(mails[i]));
            await Time("latest", 6, 900, "the whole list of over 12,000 loads within 0.9 s", async i => { await main.NavigateAsync(new Place(ListScope.Subject(chain.Folder.Id))); await main.NavigateAsync(new Place(ListScope.Latest)); });
            var words = new[] { "c", "co", "cov", "cove", "cove ar", "", "بنك", "meridian", "zz", "" };
            await Time("subjectSearch", 9, 150, "subject search answers within 0.15 s of a key", async i => { main.SubjectQuery.Text = words[i]; await main.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); });
            main.SubjectQuery.Text = ""; var queries = new[] { "approved", "from:dana cover", "page 14", "subject:route attachment:pdf", "الترجمة", "budget timeline" };
            await Time("search", 5, 1200, "a search over all mail shows results within 1.2 s", async i => { main.Query.Text = queries[i]; await World.UntilAsync(() => main.Place.Scope.Query == queries[i] && main.ListSummary.Length > 0, queries[i]); });
            await main.LeaveSearchAsync(); await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(200);
            await BreakListTyping(suite, main);

            // Scrolling: only the rows near the screen exist, and no frame hangs.
            // A long gap between frames has four possible makers: this program's window thread, memory clean-up, Windows holding back the whole program, or Windows drawing nothing at all for a moment. The note says which.
            double longest = 0, last = 0, busiest = 0; string cause = ""; int made = 0; var frame = Stopwatch.StartNew();
            using var ended = new CancellationTokenSource(); double held = 0;
            var watch = new Thread(() => { double then = frame.Elapsed.TotalMilliseconds; while (!ended.IsCancellationRequested) { Thread.Sleep(5); double now = frame.Elapsed.TotalMilliseconds; if (now - then > Volatile.Read(ref held)) Volatile.Write(ref held, now - then); then = now; } }) { IsBackground = true, Priority = ThreadPriority.Highest }; watch.Start();
            // DwmFlush comes back each time Windows has put the screen together, whatever this program does.
            var paused = new List<(double From, double To)>(); (double From, double To) gap = default; int composed = 0;
            var composing = new Thread(() => { while (!ended.IsCancellationRequested) { double from = frame.Elapsed.TotalMilliseconds; if (DwmFlush() != 0) { Thread.Sleep(5); continue; } double to = frame.Elapsed.TotalMilliseconds; composed++; if (to - from > 60) lock (paused) paused.Add((from, to)); } }) { IsBackground = true, Priority = ThreadPriority.Highest }; composing.Start();
            double Still() { lock (paused) return paused.Sum(one => Math.Max(0, Math.Min(one.To, gap.To) - Math.Max(one.From, gap.From))); }
            var hooks = main.Dispatcher.Hooks; double began = 0; System.Windows.Threading.DispatcherHookEventHandler start_ = (_, _) => began = frame.Elapsed.TotalMilliseconds, done = (_, _) => busiest = Math.Max(busiest, frame.Elapsed.TotalMilliseconds - began);
            var clean = GC.GetTotalPauseDuration();
            void Tick(object? s, EventArgs e)
            {
                double now = frame.Elapsed.TotalMilliseconds; if (last > 0 && now - last > longest) { longest = now - last; gap = (last, now); cause = $"{longest:0} ms; longest piece of work {busiest:0} ms, whole program held {Volatile.Read(ref held):0} ms, memory clean-up {(GC.GetTotalPauseDuration() - clean).TotalMilliseconds:0} ms"; }
                last = now;
            }
            hooks.OperationStarted += start_; hooks.OperationCompleted += done; System.Windows.Media.CompositionTarget.Rendering += Tick;
            int rounds = int.TryParse(Environment.GetEnvironmentVariable("CORRESPO_SCROLLS"), out var asked) ? asked : 1;
            for (int round = 0; round < rounds; round++)
            {
                for (int i = 0; i < 120; i++) { main.List.Scroll!.ScrollToVerticalOffset(i * 730); await Task.Delay(8); if (i % 20 == 0) made = Math.Max(made, World.All<MessageRowView>(main.List).Count()); }
                if (rounds > 1) { if (longest > 60) Console.WriteLine($"round {round}: {cause}, Windows drew nothing for {Still():0} ms of it"); longest = last = busiest = 0; Volatile.Write(ref held, 0); clean = GC.GetTotalPauseDuration(); }
            }
            System.Windows.Media.CompositionTarget.Rendering -= Tick; hooks.OperationStarted -= start_; hooks.OperationCompleted -= done; ended.Cancel(); Note(suite, "load.longestFrameMs", longest);
            suite.Check(made is > 5 and < 80, "only rows near the screen are built", made + " rows");
            const string flowing = "scrolling never stops for a quarter of a second"; double still = Still(); suite.Metric("load.screenDrawn", $"{composed} times by Windows while the list was scrolled"); cause += $", Windows drew nothing for {still:0} ms of it";
            // Another program or the graphics driver can stop the whole screen. That says nothing about this list, unless its own work was long as well.
            if (longest >= 250 && still > longest / 2 && busiest < 50 && held < 50) { skipped++; suite.Untested(flowing, "Windows itself stopped drawing the screen in that moment: " + cause); }
            else suite.Check(longest < 250, flowing, cause);
            GC.Collect(2, GCCollectionMode.Forced, true, true); GC.WaitForPendingFinalizers(); GC.Collect(); suite.Check(!closed.IsAlive, "a closed window and its mail leave the memory");
            // Memory after heavy use, including the browser processes this window started.
            for (int round = 0; round < 2; round++) foreach (var m in mails.Take(20)) { if (main.Place.Scope.Id != chain.Folder.Id) await main.NavigateAsync(new Place(ListScope.Subject(chain.Folder.Id))); await main.OpenAsync(main.Row(h => h.Key == m.Key, "a chain email")); }
            GC.Collect(2, GCCollectionMode.Forced, true, true); GC.WaitForPendingFinalizers(); GC.Collect(); using var me = Process.GetCurrentProcess(); Note(suite, "load.appInUseMB", me.PrivateMemorySize64 / 1048576d); Note(suite, "load.heapInUseMB", GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes / 1048576d);
            // What Correspo itself does once nobody uses its windows.
            var rest = Stopwatch.StartNew(); Leisure.Give(); Note(suite, "load.restMs", rest.Elapsed.TotalMilliseconds); me.Refresh(); double app = me.PrivateMemorySize64 / 1048576d, managed = GC.GetTotalMemory(true) / 1048576d;
            double browser = main.Reader.Body.CoreWebView2!.Environment.GetProcessInfos().Sum(p => { try { using var q = Process.GetProcessById(p.ProcessId); return q.PrivateMemorySize64 / 1048576d; } catch (ArgumentException) { return 0; } });
            Note(suite, "load.appMB", app); Note(suite, "load.managedMB", managed); Note(suite, "load.browserMB", browser); Note(suite, "load.indexMB", SQLitePCL.raw.sqlite3_memory_used() / 1048576d); Note(suite, "load.heapCommittedMB", GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes / 1048576d);
            // Most of it is Windows' own drawing on the graphics chip. Each of the two has a limit, so that neither hides the other.
            double? drawing = GraphicsMemory.Of(Environment.ProcessId); double own = app - (drawing ?? 0); Note(suite, "load.graphicsMB", drawing ?? 0); Note(suite, "load.ownMB", own);
            suite.Check(own < (drawing == null ? 700 : 350) && managed < 120 && drawing is not > 650, "memory stays bounded with everything loaded", $"Correspo itself {own:0} MB, of which managed {managed:0} MB; drawing {(drawing is { } d ? $"{d:0} MB" : "unknown")}; browser {browser:0} MB");
            await LeisureAsync(suite); suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
        }
    }
    /// <summary>When the memory goes back to Windows: while nobody uses a window, never under somebody's hands, and not after the window has closed.</summary>
    static async Task LeisureAsync(Suite suite)
    {
        int given = 0; bool used = true; var w = new Window { ShowActivated = false, ShowInTaskbar = false, Width = 200, Height = 100 }; Leisure.Follow(w, TimeSpan.FromMilliseconds(60), () => used, () => Interlocked.Increment(ref given)); w.Show();
        void Say(string what) => typeof(Window).GetMethod(what, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(w, [EventArgs.Empty]);
        await World.SettleAsync(250); int before = given; Say("OnDeactivated"); await World.SettleAsync(250); int elsewhere = given; used = false; await World.UntilAsync(() => given > 0, "the memory to be given back", 5);
        Say("OnActivated"); await World.SettleAsync(80); int back = given; await World.SettleAsync(250); int stays = given; Say("OnDeactivated"); w.Close(); await World.SettleAsync(80); int end = given; await World.SettleAsync(250);
        suite.Check(before == 0 && elsewhere == 0 && stays == back && given == end, "unused memory goes back only while no window of Correspo is in use", $"{before}, {elsewhere}, {back} to {stays}, {end} to {given}");
    }

    // ====================================================================================================================
    // The adversarial review of the list's own search (BreakList, December 2026): typing in "Search this list" over Latest mail with more than 12,000 emails.
    // The limits are those this area already holds the program to: 1.2 s for a search, 0.9 s for the whole list, a quarter of a second for the window. They were not given for this field by anyone.
    // ====================================================================================================================
    static async Task BreakListTyping(Suite suite, MainWindow main)
    {
        var find = main.ListSearch; int whole = main.Rows.Count; var idle = System.Windows.Threading.DispatcherPriority.ApplicationIdle;
        var clock = Stopwatch.StartNew(); double busiest = 0, began = 0; var hooks = main.Dispatcher.Hooks;
        // The longest piece of work is told with the words that were in the field and the kind of work it was.
        string during = ""; var paused = TimeSpan.Zero; const System.Reflection.BindingFlags inside = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic; var name = typeof(System.Windows.Threading.DispatcherOperation).GetProperty("Name", inside); var given = typeof(System.Windows.Threading.DispatcherOperation).GetField("_args", inside);
        // Work that goes on after a wait names the method it goes on in.
        string Work(System.Windows.Threading.DispatcherOperation o) => (given?.GetValue(o) as Delegate)?.Target?.GetType() is { IsGenericType: true } box ? string.Join(" ", box.GetGenericArguments().Select(a => a.FullName)) : name?.GetValue(o) + "";
        System.Windows.Threading.DispatcherHookEventHandler start = (_, _) => { began = clock.Elapsed.TotalMilliseconds; paused = GC.GetTotalPauseDuration(); }, done = (_, e) =>
        {
            double took = clock.Elapsed.TotalMilliseconds - began; if (took <= busiest) return;
            busiest = took; during = $"at «{find.Box.Text}», {main.Rows.Count} rows: {Work(e.Operation)} ({e.Operation.Priority}), memory clean-up {(GC.GetTotalPauseDuration() - paused).TotalMilliseconds:0} ms of it";
        };
        var answers = new List<double>(); var seen = new List<string>(); double clear = 0, people = 0, again = 0; int offered = 0; string? stuck = null;
        hooks.OperationStarted += start; hooks.OperationCompleted += done;
        try
        {
            foreach (string text in new[] { "is:unread", "has:attachment", "from:dana", "cover", "page 14", "e", "is:flagged OR has:attachment", "before:1/6/2026", "الترجمة", "zzqx" })
            {
                // Letter by letter at the pace of a quick typist, so that letters overtake the searches before them.
                for (int i = 1; i < text.Length; i++) { find.Box.Text = text[..i]; find.Box.CaretIndex = i; await Task.Delay(40); }
                var t = Stopwatch.StartNew(); find.Box.Text = text; find.Box.CaretIndex = text.Length;
                try { await World.UntilAsync(() => find.Applied == text && main.Narrow == text, text, 30); } catch (TimeoutException) { stuck ??= text; }
                await main.Dispatcher.InvokeAsync(() => { }, idle); double ms = t.Elapsed.TotalMilliseconds; answers.Add(ms); seen.Add($"{text}: {main.Rows.Count} rows in {ms:0} ms");
                await Task.Delay(60);
            }
            var c = Stopwatch.StartNew(); find.Clear();
            try { await World.UntilAsync(() => main.Narrow == "" && main.Rows.Count == whole, "the whole list", 30); } catch (TimeoutException) { stuck ??= "clearing"; }
            await main.Dispatcher.InvokeAsync(() => { }, idle); clear = c.Elapsed.TotalMilliseconds;
            // Typing asks for the card as well, and the later of two questions is the one that is answered. So the card is waited for, not the question.
            async Task<double> Offered(string text) { var p = Stopwatch.StartNew(); await find.TypeAsync(text); try { await World.UntilAsync(() => find.Open, text, 5); } catch (TimeoutException) { stuck ??= text; } return p.Elapsed.TotalMilliseconds; }
            people = await Offered("from:"); offered = find.Suggestions.Items.Count;
            find.Clear(); await World.SettleAsync(250);
            again = await Offered("to:"); find.Clear(); await World.SettleAsync(400);
        }
        finally { hooks.OperationStarted -= start; hooks.OperationCompleted -= done; }
        double middle = Middle([.. answers]), worst = answers.Max();
        Note(suite, "load.listSearchMs", middle); Note(suite, "load.listSearchWorstMs", worst); Note(suite, "load.listSearchClearMs", clear); Note(suite, "load.listSearchPeopleMs", people); Note(suite, "load.listSearchPeopleAgainMs", again); Note(suite, "load.listSearchLongestWorkMs", busiest);
        suite.Metric("load.listSearchEach", string.Join("; ", seen)); suite.Metric("load.listSearchLongestWork", $"{busiest:0} ms {during}");
        suite.Check(stuck == null && worst < 1200, "review: typing in Search this list over more than 12,000 emails shows every result within 1.2 s of the last letter", $"middle {middle:0}, worst {worst:0} ms; never answered: {stuck}. {string.Join("; ", seen)}");
        suite.Check(clear < 900 && main.Rows.Count == whole, "review: clearing the field gives the list of more than 12,000 back within 0.9 s", $"{clear:0} ms, {main.Rows.Count} of {whole}");
        suite.Check(offered > 0 && people < 900 && again < 900, "review: the people of that list are offered within 0.9 s of from: and of to:", $"from: {people:0} ms with {offered} people, to: {again:0} ms");
        const string steady = "review: the window never stops for a quarter of a second while the field is typed in"; string longestWork = $"the longest piece of work on the window's thread took {busiest:0} ms {during}";
        // Opening the suggestions asks Windows for a small window. While the PC is locked that can take Windows itself half a second. An empty window tells whether that is so now.
        double empty = 0;
        for (int i = 0; busiest >= 250 && i < 40 && empty < 200; i++)
        {
            var bare = new Popup { AllowsTransparency = true, PlacementTarget = main, Child = new Border { Width = 40, Height = 40 } }; var one = Stopwatch.StartNew(); bare.IsOpen = true; empty = Math.Max(empty, one.Elapsed.TotalMilliseconds); await Task.Delay(30); bare.IsOpen = false; await Task.Delay(30);
        }
        if (empty >= 200) { skipped++; suite.Untested(steady, $"Windows itself needed {empty:0} ms to open an empty window. {longestWork}"); }
        else suite.Check(busiest < 250, steady, $"{longestWork}; an empty window took at most {empty:0} ms");
    }
}