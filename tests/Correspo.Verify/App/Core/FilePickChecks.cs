using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Correspo.Controlled;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>
/// Choosing files with Foldera's Quick Picker. Windows' real file dialog is opened, and a stand-in with Foldera's window titles, shortcut number and way of filling the name takes Foldera's place.
/// </summary>
sealed class FilePickChecks : IChecks
{
    public string Area => "Choosing files";
    public int Minimum => 46;
    public int Order => 18;

    [DllImport("user32.dll")] static extern bool EnumWindows(Each each, nint data);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint window, Each each, nint data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, StringBuilder name, int size);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(nint window);
    [DllImport("user32.dll")] static extern nint GetParent(nint window);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(nint window, int message, nint w, nint l);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(nint window, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")] static extern nint SendMessageTimeout(nint window, uint message, nint w, string text, uint flags, uint timeout, out nint result);
    delegate bool Each(nint window, nint data);
    static string Class(nint h) { var b = new StringBuilder(128); GetClassName(h, b, 128); return b.ToString(); }
    static nint Dialog() { nint found = 0; EnumWindows((h, _) => { GetWindowThreadProcessId(h, out uint id); if (id == Environment.ProcessId && Class(h) == "#32770" && IsWindowVisible(h)) found = h; return found == 0; }, 0); return found; }
    static nint Editor(nint dialog) { nint edit = 0; EnumChildWindows(dialog, (h, _) => { if (Class(h) == "Edit" && IsWindowVisible(h)) for (nint at = h; at != 0 && at != dialog; at = GetParent(at)) if (GetDlgCtrlID(at) is 0x480 or 0x47C) edit = h; return true; }, 0); return edit; }
    static string Words(DependencyObject of) => string.Join(" ", World.All<TextBlock>(of).Where(t => t.IsVisible && t.Text.Length > 1).Select(t => t.Text));
    static bool Hidden(nint dialog) => GetLayeredWindowAttributes(dialog, out _, out byte alpha, out _) && alpha == 0;

    /// <summary>Foldera as the outside sees it: a window that answers its shortcut with a second window, which fills the name in and goes.</summary>
    sealed class Double : IDisposable
    {
        readonly Dispatcher ui; Window main = null!, picker = null!;
        /// <summary>What the picker writes: null stands for Cancel. It isn't asked at all when Answers is false.</summary>
        public string? Choice; public bool Answers = true; public int Slow; public int Asked; public nint Shortcut; public bool Unseen;
        /// <summary>The folder it is in, when it is asked for one, and the entry that is selected there. Then it stays until it is closed from outside or Opens is given.</summary>
        public string? Place, Selected; public string? Opens; public nint Handle;
        /// <summary>The page and the accent of a Foldera in these colours. Without them the stand-in looks like nothing in particular.</summary>
        public (Color Page, Color Accent)? Look;
        public Double()
        {
            var ready = new TaskCompletionSource<Dispatcher>();
            var thread = new Thread(() =>
            {
                main = Make("Foldera"); main.Show(); HwndSource.FromHwnd(new WindowInteropHelper(main).Handle).AddHook((nint _, int message, nint w, nint l, ref bool handled) => { if (message == 0x0312) { handled = true; Shortcut = w; Asked++; if (Answers && Slow > 0) { var late = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Slow) }; late.Tick += (_, _) => { late.Stop(); Open(); }; late.Start(); } else if (Answers) Open(); } return 0; });
                ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run();
            }) { IsBackground = true }; thread.SetApartmentState(ApartmentState.STA); thread.Start(); ui = ready.Task.GetAwaiter().GetResult();
        }
        static Window Make(string title) => new() { Title = title, Width = 220, Height = 120, Left = 40, Top = 40, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow };
        /// <summary>What Quick Picker shows of itself: tabs, the way to the folder, its list, and the last row.</summary>
        Window Folders(string place)
        {
            Button Named(string name) { var b = new Button { Content = Path.GetFileName(name), Height = 28 }; AutomationProperties.SetName(b, name); return b; }
            ScrollViewer Strip(IEnumerable<UIElement> items) { var line = new StackPanel { Orientation = Orientation.Horizontal }; foreach (var i in items) line.Children.Add(i); return new() { Content = line, Height = 34, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden }; }
            var root = new DockPanel(); void Dockd(UIElement e, Dock at) { DockPanel.SetDock(e, at); root.Children.Add(e); }
            var way = new List<string>(); for (string? at = place; at != null; at = Path.GetDirectoryName(at)) way.Insert(0, at);
            Dockd(Strip([Named(@"C:\Another tab"), Named("Close tab")]), Dock.Top); Dockd(Strip(way.Select(Named)), Dock.Top); Dockd(Strip([Named("New folder"), Named("Undo")]), Dock.Top);
            var last = new DockPanel { Height = 58, Margin = new(16, 0, 16, 0) }; var use = Named("Use file"); var cancel = Named("Cancel  Esc"); foreach (var b in new[] { use, cancel }) { b.Height = 35; b.Width = 90; DockPanel.SetDock(b, Dock.Right); last.Children.Add(b); }
            last.Children.Add(new TextBlock { Text = "Quick Picker", VerticalAlignment = VerticalAlignment.Center }); Dockd(last, Dock.Bottom);
            var list = new ListBox { Width = 300 }; AutomationProperties.SetName(list, place);
            foreach (var e in new DirectoryInfo(place).EnumerateFileSystemInfos()) { var item = new ListBoxItem { Content = e.Name, IsSelected = e.Name == Selected }; AutomationProperties.SetName(item, $"{e.Name}\nDate modified: today\n{(e is DirectoryInfo ? "Folder" : "8 bytes")}"); list.Items.Add(item); }
            var columns = new StackPanel { Orientation = Orientation.Horizontal }; columns.Children.Add(list); root.Children.Add(new ScrollViewer { Content = columns });
            if (Look is { } look)
            {
                var shades = Palette.ColorsFor("Custom", $"#{look.Accent.R:X2}{look.Accent.G:X2}{look.Accent.B:X2}", look.Page); Brush B(string key) => new SolidColorBrush(shades[key]);
                root.Background = B("Bar"); list.Background = B("Paper"); list.Width = 420; var folders = new WrapPanel { Width = 300, Background = B("Paper") }; for (int i = 0; i < 6; i++) folders.Children.Add(new Border { Width = 14, Height = 11, Margin = new(9), Background = B("Accent") }); columns.Children.Add(folders);
                var plain = new ControlTemplate(typeof(Button)); var face = new FrameworkElementFactory(typeof(Border)); face.SetValue(Border.BackgroundProperty, B("Accent")); face.SetValue(UIElement.OpacityProperty, .38); plain.VisualTree = face; use.Template = plain; use.IsEnabled = false;
            }
            return new() { Title = "Foldera \u00B7 Quick Picker", Width = 900, Height = 420, Left = 60, Top = 60, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Content = root };
        }
        void Open()
        {
            if (Place != null)
            {
                picker = Folders(Place); picker.Show(); Handle = new WindowInteropHelper(picker).Handle;
                if (Opens is { } file) { var soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; soon.Tick += (_, _) => { soon.Stop(); SendMessageTimeout(Editor(Dialog()), 0x000C, 0, file, 0x22, 1000, out _); picker.Close(); }; soon.Start(); }
                return;
            }
            picker = Make("Foldera \u00B7 Quick Picker"); picker.Show();
            var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            later.Tick += (_, _) => { later.Stop(); nint dialog = Dialog(); Unseen = Hidden(dialog); if (Choice != null) SendMessageTimeout(Editor(dialog), 0x000C, 0, Choice, 0x22, 1000, out _); picker.Close(); }; later.Start();
        }
        /// <summary>Opens another folder in the picker that is on screen.</summary>
        public void Go(string place) => ui.Invoke(() => { Place = place; Selected = null; var next = Folders(place); var shown = next.Content; next.Content = null; next.Close(); picker.Content = shown; picker.UpdateLayout(); });
        /// <summary>What the picker shows, as its pixels. On the desktop the checks run on, Windows composes no picture of a window.</summary>
        public (int[] Pixels, int Width, int Height) Drawn() => ui.Invoke(() =>
        {
            picker.UpdateLayout(); double scale = VisualTreeHelper.GetDpi(picker).DpiScaleX; int width = (int)Math.Round(picker.ActualWidth * scale), height = (int)Math.Round(picker.ActualHeight * scale);
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32); bitmap.Render((Visual)picker.Content); var pixels = new int[width * height]; bitmap.CopyPixels(pixels, width * 4, 0); return (pixels, width, height);
        });
        public void Leave(bool open) => ui.Invoke(() => { if (open) { picker = Make("Foldera \u00B7 Quick Picker"); picker.Show(); } else picker.Close(); });
        public void Dispose() { ui.Invoke(() => main.Close()); ui.InvokeShutdown(); }
    }

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "choosing", prefs: p => p.Theme = "Light"); var owner = w.Main;
        string folder = suite.Folder("to choose"), one = Path.Combine(folder, "First figures.csv"), two = Path.Combine(folder, "Second \u0646\u0635.txt"), picture = Path.Combine(folder, "Cover.png");
        File.WriteAllText(one, "a;b"); File.WriteAllText(two, "words"); File.WriteAllBytes(picture, PracticeWorld.Picture(new("https://pictures.example/a.png")));
        suite.Check(FilePick.Fits("All files|*.*", one) && FilePick.Fits("Pictures|*.png;*.jpg", "C:\\a\\B.PNG") && !FilePick.Fits("Pictures|*.png;*.jpg", one) && !FilePick.Fits("Email message (*.eml)|*.eml", "C:\\x.eml.exe"), "the kinds of file a choice takes are told apart");
        suite.Check(QuickPick.Find() == null, "a check never reaches the Foldera on this PC by accident");
        const string all = "All files|*.*", pictures = "Pictures|*.png;*.jpg";
        // What stands behind a dialog that is shown to the user: whether it is really visible, and then Cancel.
        async Task<(string[] Files, bool Shown, long Took)> Choose(string filter, bool many = true, string? start = null, int patience = 7000)
        {
            bool shown = false; var clock = System.Diagnostics.Stopwatch.StartNew();
            var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) }; long seen = -1;
            watch.Tick += (_, _) =>
            {
                nint dialog = Dialog(); if (dialog == 0) return;
                bool visible = !Hidden(dialog); if (visible && seen < 0) seen = clock.ElapsedMilliseconds; if (!visible) seen = -1;
                // Seen for a moment is no showing: it has to stay.
                if (visible && clock.ElapsedMilliseconds - seen > 500 && Editor(dialog) != 0 || clock.ElapsedMilliseconds > patience) { shown = visible; PostMessage(dialog, 0x0111, 2, 0); }
            };
            watch.Start(); string[] files; try { files = FilePick.Open(owner, "Attach files", filter, many, start); } finally { watch.Stop(); }
            long took = clock.ElapsedMilliseconds; await World.SettleAsync(100); return (files, shown, took);
        }

        using (var foldera = new Double())
        {
            QuickPick.Stand = (uint)Environment.ProcessId;
            try
            {
                foldera.Choice = one; var got = await Choose(all);
                suite.Equal(one, string.Join("|", got.Files), "a file chosen in Quick Picker is what Correspo gets");
                suite.Check(foldera.Asked == 1 && foldera.Shortcut == 0x4644, "Foldera is asked once, through its own shortcut", $"{foldera.Asked}, {foldera.Shortcut:X}");
                suite.Check(foldera.Unseen && !got.Shown, "Windows' dialog stays out of sight meanwhile"); suite.Metric("a choice through Quick Picker, half a second of it the stand-in's", $"{got.Took} ms");
                foldera.Choice = $"\"{one}\" \"{two}\""; got = await Choose(all); suite.Equal(one + "|" + two, string.Join("|", got.Files.Order(StringComparer.Ordinal)), "so are several, one with an Arabic name");
                foldera.Choice = null; got = await Choose(all); suite.Check(got.Files.Length == 0 && !got.Shown, "closing Quick Picker without a choice chooses nothing, and no dialog comes after it", $"{got.Files.Length}, {got.Shown}, {got.Took} ms");
                foldera.Choice = one; got = await Choose(pictures, many: false); suite.Check(got.Files.Length == 0 && World.All<System.Windows.Controls.TextBlock>(owner).Any(t => t.IsVisible && t.Text.Contains("First figures.csv can't be used here.", StringComparison.Ordinal)), "a file of the wrong kind is refused with a word about the right ones");
                foldera.Choice = picture; got = await Choose(pictures, many: false); suite.Equal(picture, string.Join("|", got.Files), "and one of the right kind is taken");
                foldera.Choice = Path.Combine(folder, "Gone since.txt"); got = await Choose(all); suite.Check(got.Files.Length == 0, "a file that is gone is not chosen");
                await World.UntilAsync(() => Dialog() == 0, "Windows' dialogs to be gone", 10);

                // The very first choice after a start, with a Foldera that has a lot to do, is Foldera's all the same.
                foldera.Slow = 3200; foldera.Choice = one; got = await Choose(all, patience: 12000); suite.Check(got.Files.Length == 1 && !got.Shown && got.Took > 3200, "a Foldera that needs seconds to answer is waited for", $"{got.Files.Length}, {got.Shown}, {got.Took} ms"); foldera.Slow = 0;
                QuickPick.Answer = 1500; foldera.Answers = false; got = await Choose(all, patience: 12000); suite.Check(got.Files.Length == 0 && got.Shown && got.Took < 9000, "when Quick Picker doesn't come, Windows' dialog is shown", $"{got.Shown}, {got.Took} ms");
                suite.Check(World.All<System.Windows.Controls.TextBlock>(owner).Any(t => t.IsVisible && t.Text.StartsWith("Foldera didn't answer", StringComparison.Ordinal)) && owner.IsEnabled, "and Correspo says why");
                foldera.Answers = true; int asked = foldera.Asked; Shell.FileManager.AboveStand = true; got = await Choose(all); Shell.FileManager.AboveStand = null;
                suite.Check(got.Shown && foldera.Asked == asked && got.Took < 3000 && World.All<System.Windows.Controls.TextBlock>(owner).Any(t => t.IsVisible && t.Text == Shell.FileManager.Away), "a Foldera with administrator rights isn't waited for, and Correspo says what to do", $"{got.Shown}, {got.Took} ms");
                got = await Choose(all, start: folder); suite.Check(got.Shown && foldera.Asked == asked, "a choice that has to begin in a certain folder stays with Windows' dialog");
                foldera.Leave(true); got = await Choose(all); suite.Check(got.Shown && foldera.Asked == asked, "a Quick Picker that is open for something else is left alone, and Windows' dialog is shown"); foldera.Leave(false);

                // In a draft
                World.Click(owner.CommandButton(MailCommand.New)); var view = await owner.ComposerAsync(); foldera.Choice = $"\"{one}\" \"{two}\"";
                World.Click(World.ById<System.Windows.Controls.Button>(view, "Compose.Attach")); await World.UntilAsync(() => World.Menus().Count > 0, "the menu of Attach"); World.Click(World.Menus().Last().Items.OfType<System.Windows.Controls.MenuItem>().First(m => (string)m.Header == "Choose files…")); await World.UntilAsync(() => view.Files.Items.Count == 2, "the two files on the draft", 15);
                suite.Equal("First figures.csv|Second \u0646\u0635.txt", string.Join("|", view.Files.Items.Select(a => a.Name).Order(StringComparer.Ordinal)), "Attach in a draft brings the files chosen in Quick Picker");
                await World.ShotAsync(owner, Path.Combine(suite.Evidence, "chosen-with-quick-picker.png"));
            }
            finally { QuickPick.Stand = null; Shell.FileManager.AboveStand = null; }
        }
        await FoldersAsync(suite, w, owner, folder);
        QuickPick.Stand = (uint)Environment.ProcessId; try { suite.Check(QuickPick.Find() == null, "without a Foldera that is open there is only Windows' dialog"); } finally { QuickPick.Stand = null; }
        var plain = await Choose(all); suite.Check(plain.Shown && plain.Files.Length == 0, "and it opens and can be cancelled as ever", $"{plain.Shown}, {plain.Took} ms");
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out Edges edges);
    struct Edges { public int Left, Top, Right, Bottom; }
    /// <summary>Saving and choosing a folder: the picker chooses where, and Correspo's own row over its last one says what and does it.</summary>
    static async Task FoldersAsync(Suite suite, World w, MainWindow owner, string folder)
    {
        string inner = Path.Combine(folder, "Final files"); Directory.CreateDirectory(inner); File.WriteAllText(Path.Combine(inner, "There already.txt"), "old");
        using var foldera = new Double { Place = folder }; QuickPick.Stand = (uint)Environment.ProcessId;
        // Runs something once the row knows its folder, and ends every choice that takes too long, so that nothing waits for a person.
        async Task<(T Got, bool Windows, long Took)> During<T>(Func<T> choose, Func<FolderBar, bool>? act)
        {
            bool shown = false; var clock = System.Diagnostics.Stopwatch.StartNew(); var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) }; long seen = -1;
            watch.Tick += (_, _) =>
            {
                nint dialog = Dialog(); if (dialog != 0 && !Hidden(dialog)) { if (seen < 0) seen = clock.ElapsedMilliseconds; if (clock.ElapsedMilliseconds - seen > 500) { shown = true; PostMessage(dialog, 0x0111, 2, 0); } return; }
                if (Application.Current.Windows.OfType<FolderBar>().FirstOrDefault(b => b.IsVisible) is { } bar && act != null) try { if (act(bar)) act = null; } catch (Exception e) { act = null; suite.Check(false, "a step in the row completes", e.ToString()); PostMessage(foldera.Handle, 0x0010, 0, 0); }
                if (clock.ElapsedMilliseconds > 9000 && foldera.Handle != 0) PostMessage(foldera.Handle, 0x0010, 0, 0);
            };
            watch.Start(); T got; try { got = choose(); } finally { watch.Stop(); }
            long took = clock.ElapsedMilliseconds; await World.SettleAsync(150); return (got, shown, took);
        }
        string? Save(string name, string filter = "All files|*.*") => FilePick.Save(owner, "Save attachment", name, filter);
        try
        {
            string says = "", place = ""; Edges row = default, whole = default; bool enabled = false;
            var one = await During(() => Save("Cover note.txt"), bar =>
            {
                if (bar.Folder == null) return false;
                says = $"{bar.Says}, {AutomationProperties.GetName(bar.Accept)}, {bar.Box.Text}"; enabled = bar.Accept.IsEnabled; GetWindowRect(new WindowInteropHelper(bar).Handle, out row); GetWindowRect(foldera.Handle, out whole); place = bar.Folder; World.Click(bar.Accept); return true;
            });
            suite.Equal(Path.Combine(folder, "Cover note.txt"), one.Got ?? "nothing", "Save as asks in Foldera, and saves in the folder that is open there"); suite.Metric("a folder chosen in the stand-in", $"{one.Took} ms");
            suite.Check(!one.Windows && says == $"in {Path.GetFileName(folder)}, Save, Cover note.txt" && enabled && place == folder, "Correspo's row says the name and the folder before anything is saved, and Windows' dialog stays out of sight", says);
            suite.Check(row.Left > whole.Left && row.Right < whole.Right && row.Bottom < whole.Bottom && row.Bottom > whole.Bottom - 40 && row.Right - row.Left > (whole.Right - whole.Left) * .9, "the row lies over the picker's last one, inside its edges", $"{row.Left},{row.Top} to {row.Right},{row.Bottom} in {whole.Left},{whole.Top} to {whole.Right},{whole.Bottom}");

            foldera.Selected = "Final files";
            one = await During(() => Save("Cover note"), bar => { if (bar.Folder == null) return false; bar.Box.Text = "Another name.txt"; World.Click(bar.Accept); return true; });
            suite.Equal(Path.Combine(inner, "Another name.txt"), one.Got ?? "nothing", "a folder that is selected is the one that is meant, and the name can be written");
            foldera.Selected = "First figures.csv"; one = await During(() => Save("Cover note.txt"), bar => { if (bar.Folder == null) return false; World.Click(bar.Accept); return true; });
            suite.Equal(Path.Combine(folder, "Cover note.txt"), one.Got ?? "nothing", "a file that is selected changes nothing about the folder");

            foldera.Selected = "Final files"; says = ""; Correspo.Shell.Dialog.Answer = null;
            one = await During(() => Save("There already.txt"), bar => { if (bar.Folder == null) return false; says = $"{bar.Says}, {AutomationProperties.GetName(bar.Accept)}"; World.Click(bar.Accept); return true; });
            suite.Check(says == "Already in Final files, Replace" && one.Got == Path.Combine(inner, "There already.txt"), "a name that is taken is said before it is saved, and the button says Replace", says);
            says = ""; one = await During(() => Save("a.txt"), bar => { if (bar.Folder == null) return false; bar.Box.Text = "a:b.txt"; says = $"{bar.Says} {bar.Accept.IsEnabled}"; bar.Box.Text = ""; says += $" {bar.Accept.IsEnabled}"; World.Click(World.ById<Button>(bar, "Folder.Cancel")); return true; });
            suite.Check(says.StartsWith("A name can't contain", StringComparison.Ordinal) && says.EndsWith("False False", StringComparison.Ordinal), "a name Windows can't write is explained, and neither it nor an empty one can be saved", says); suite.Check(one.Got == null && !one.Windows, "Cancel saves nothing, and no dialog comes after it");
            one = await During(() => Save("Report", "PDF (*.pdf)|*.pdf"), bar => { if (bar.Folder == null) return false; World.Click(bar.Accept); return true; }); suite.Equal(Path.Combine(inner, "Report.pdf"), one.Got ?? "nothing", "a PDF gets its extension when the name has none");
            one = await During(() => Save("a.txt"), bar => { PostMessage(foldera.Handle, 0x0010, 0, 0); return true; }); suite.Check(one.Got == null && !one.Windows, "closing the picker saves nothing either");

            // The date and the sender of the email, in the name.
            var naming = new Naming(new(2026, 3, 9), "Nora Haddad", new() { NameDate = "yyyy-MM-dd" }); var steps = new List<string>(); string pointers = ""; string? written = await Named(bar =>
            {
                Button date = World.ById<Button>(bar, "Folder.date"), sender = World.ById<Button>(bar, "Folder.sender"); steps.Add(AutomationProperties.GetName(date) + " / " + AutomationProperties.GetName(sender)); pointers = $"{Pointer(date)}, {Pointer(sender)}, {Pointer((UIElement)VisualTreeHelper.GetParent(date))}"; World.Click(date); steps.Add(bar.Box.Text); World.Click(sender); steps.Add(bar.Box.Text); steps.Add(AutomationProperties.GetName(date)); World.Click(date); steps.Add(bar.Box.Text); World.Click(date); World.Click(bar.Accept);
            });
            async Task<string?> Named(Action<FolderBar> act) => (await During(() => FilePick.Save(owner, "Save attachment", "Plan.pdf", naming: naming), bar => { if (bar.Folder == null) return false; act(bar); return true; })).Got;
            suite.Equal("Add the date, 2026-03-09 to the name / Add the sender, Nora Haddad to the name | 2026-03-09 Plan.pdf | 2026-03-09 Plan - Nora Haddad.pdf | Take the date out of the name | Plan - Nora Haddad.pdf", string.Join(" | ", steps), "one button adds the date to the name, one the sender, and each takes its own out again"); suite.Equal("2026-03-09 Plan - Nora Haddad.pdf", Path.GetFileName(written) ?? "nothing", "the file gets that name");
            suite.Equal("Arrow, Arrow, IBeam", pointers, "over these buttons the pointer is the ordinary one, though the field around them has the one for text");
            // What the mouse shows: the pointer of the thing under it, or of the nearest thing around it that has one.
            static string Pointer(DependencyObject? on) { for (; on != null; on = VisualTreeHelper.GetParent(on)) if ((on as FrameworkElement)?.Cursor is { } c) return c.ToString(); return "none"; }
            var set = new Naming(new(2026, 3, 9), "Nora Haddad", new() { NameDate = "yyyy-MM-dd" }); await During(() => FilePick.Folder(owner, "Save all attachments", set), bar => { if (bar.Folder == null) return false; World.Click(World.ById<Button>(bar, "Folder.date")); World.Click(bar.Accept); return true; }); suite.Check(set.Dated && !set.Signed && set.Apply("Plan.pdf") == "2026-03-09 Plan.pdf", "for several files the same buttons speak for every name");
            await During(() => Save("a.txt"), bar => { suite.Check(World.All<Button>(bar).All(b => AutomationProperties.GetAutomationId(b) != "Folder.date"), "a file that came with no email has neither"); World.Click(World.ById<Button>(bar, "Folder.Cancel")); return true; });

            // The kinds of file, and the end of a name.
            const string kinds = "Email message (*.eml)|*.eml|PDF (*.pdf)|*.pdf|Text only (*.txt)|*.txt"; says = "";
            one = await During(() => Save("Route 03.eml", kinds), bar =>
            {
                if (bar.Folder == null) return false; var type = World.ById<Button>(bar, "Folder.Kind"); says = Words(type); World.Click(type);
                var menu = bar.Offered!.Items.OfType<MenuItem>().ToList(); bar.Offered.IsOpen = false;
                says += $", {string.Join(" | ", menu.Select(m => m.Header + (m.IsChecked ? " now" : "")))}"; menu.First(m => ((string)m.Header).StartsWith("PDF", StringComparison.Ordinal)).RaiseEvent(new(MenuItem.ClickEvent)); says += $", {bar.Box.Text}, {Words(type)}"; World.Click(bar.Accept); return true;
            });
            suite.Check(says == ".eml, Email message (.eml) now | PDF (.pdf) | Text only (.txt), Route 03.pdf, .pdf" && one.Got == Path.Combine(inner, "Route 03.pdf"), "an email can be saved as another kind of file, chosen beside its name", $"{says}: {one.Got}");
            one = await During(() => Save("Route 03.eml", kinds), bar => { if (bar.Folder == null) return false; bar.Box.Text = "Notes.txt"; says = Words(World.ById<Button>(bar, "Folder.Kind")); World.Click(bar.Accept); return true; });
            suite.Check(says == ".txt" && one.Got == Path.Combine(inner, "Notes.txt"), "writing the end by hand does the same", $"{says}: {one.Got}");
            one = await During(() => Save("Cover.docx"), bar => { if (bar.Folder == null) return false; bar.Box.Text = "Cover v1.2"; says = World.All<Button>(bar).Any(b => AutomationProperties.GetAutomationId(b) == "Folder.Kind") ? "a choice" : Words(bar); World.Click(bar.Accept); return true; });
            suite.Check(one.Got == Path.Combine(inner, "Cover v1.2.docx") && says.Contains(".docx", StringComparison.Ordinal), "a file keeps the end that says what it is, and the row shows it", $"{says}: {one.Got}");
            one = await During(() => Save("Cover.jpeg"), bar => { if (bar.Folder == null) return false; bar.Box.Text = "Cover.jpg"; World.Click(bar.Accept); return true; });
            suite.Equal(Path.Combine(inner, "Cover.jpg"), one.Got ?? "nothing", "and one that is written on purpose is left as it is");

            // The colours of the picker it lies on, a dark one with a green accent and a light one.
            foreach (var (page, accent) in new[] { (Color.FromRgb(0x24, 0x24, 0x26), Color.FromRgb(0x4C, 0xB0, 0x78)), (Color.FromRgb(0xF7, 0xF2, 0xE9), Color.FromRgb(0x8A, 0x3A, 0x5C)) })
            {
                foldera.Look = (page, accent); Color seen = default, mark = default, ground = default; string shot = Path.Combine(suite.Evidence, $"save-row-{(Palette.Dark(page) ? "dark" : "light")}.png");
                one = await During(() => Save("Cover note.txt"), bar =>
                {
                    if (bar.Folder == null) return false;
                    if (bar.Resources["Paper"] is null)
                    {
                        var view = Task.Run(() => PickerView.Read(foldera.Handle)).GetAwaiter().GetResult(); if (view == null) return false; GetWindowRect(foldera.Handle, out var whole); var (pixels, width, height) = foldera.Drawn(); var line = view.Row; line.Offset(-whole.Left, -whole.Top); var use = view.Use; use.Offset(-whole.Left, -whole.Top);
                        if (PickerTone.Of(pixels, width, height, line, use, view.Ready) is not { } tone) throw new InvalidOperationException("no colours were found"); bar.Dress(tone);
                    }
                    var paper = (SolidColorBrush)bar.Resources["Paper"];
                    seen = paper.Color; mark = ((SolidColorBrush)bar.Resources["AccentFill"]).Color; ground = ((SolidColorBrush)bar.Background).Color; World.Shot(bar, shot); World.Click(World.ById<Button>(bar, "Folder.Cancel")); return true;
                });
                var shades = Palette.ColorsFor("Custom", $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}", page);
                suite.Check(seen == page && mark == shades["Accent"] && ground == shades["Bar"], $"The row takes the {(Palette.Dark(page) ? "dark" : "light")} colours of the picker it lies on", $"page {seen} for {page}, accent {mark} for {shades["Accent"]}, ground {ground} for {shades["Bar"]}");
            }
            foldera.Look = null;

            // Save pressed in the same moment as another folder: what counts is the folder that is open then, and a file there isn't replaced unsaid.
            foldera.Selected = null; one = await During(() => Save("Quick.txt"), bar => { if (bar.Folder == null) return false; foldera.Go(inner); World.Click(bar.Accept); return true; });
            suite.Equal(Path.Combine(inner, "Quick.txt"), one.Got ?? "nothing", "Save pressed right after another folder was opened saves in that one");
            foldera.Place = folder; says = ""; int pressed = 0; one = await During(() => Save("There already.txt"), bar =>
            {
                if (bar.Folder == null) return false; if (pressed++ == 0) { foldera.Go(inner); World.Click(bar.Accept); return false; }
                if (bar.Folder != inner || bar.Pressed) return false; says = $"{AutomationProperties.GetName(bar.Accept)} {bar.Chosen == null}"; World.Click(World.ById<Button>(bar, "Folder.Cancel")); return true;
            });
            suite.Check(says == "Replace True" && one.Got == null, "and where a file of that name lies in it, the button first says Replace", says);
            // Agreed to replace one file, while the picker had just gone to a folder with another file of that name.
            string other = Path.Combine(folder, "Older files"); Directory.CreateDirectory(other); File.WriteAllText(Path.Combine(other, "There already.txt"), "another"); foldera.Place = inner; says = ""; pressed = 0;
            one = await During(() => Save("There already.txt"), bar =>
            {
                if (bar.Folder == null) return false; if (pressed++ == 0) { says = AutomationProperties.GetName(bar.Accept); foldera.Go(other); World.Click(bar.Accept); return false; }
                if (bar.Folder != other || bar.Pressed) return false; says += $" {AutomationProperties.GetName(bar.Accept)} {bar.Chosen == null}"; World.Click(World.ById<Button>(bar, "Folder.Cancel")); return true;
            });
            suite.Check(says == "Replace Replace True" && one.Got == null, "agreeing to replace one file never replaces another of the same name", says); foldera.Place = folder; foldera.Selected = "Final files";

            string there = Path.Combine(inner, "There already.txt"); foldera.Opens = there; Correspo.Shell.Dialog.Asked.Clear(); int answer = 1; Correspo.Shell.Dialog.Answer = (_, _) => answer;
            one = await During(() => Save("a.txt"), null); string? refused = one.Got; answer = 0; one = await During(() => Save("a.txt"), null);
            suite.Check(refused == null && one.Got == there && Correspo.Shell.Dialog.Asked.Count == 2 && Correspo.Shell.Dialog.Asked[0].Contains("There already.txt", StringComparison.Ordinal), "a file opened in the picker is the one to replace, after a question", $"{refused} {one.Got} {Correspo.Shell.Dialog.Asked.Count}"); Correspo.Shell.Dialog.Answer = null; foldera.Opens = null;

            says = ""; var many = await During(() => FilePick.Folder(owner, "Save all attachments"), bar => { if (bar.Folder == null) return false; says = $"{bar.Says}, {AutomationProperties.GetName(bar.Accept)}, {World.All<TextBox>(bar).Count()}"; World.Click(bar.Accept); return true; });
            suite.Check(many.Got == inner && says == "Final files, Save here, 0", "Save all asks for a folder only, in the same way", $"{many.Got}: {says}");

            // In the app: Save as on an attachment
            await owner.SubjectAsync("route 03", Mail.Route); await owner.OpenAsync(owner.Row(x => x.Outgoing && x.AttachmentNames.Contains("Cove_AR26_Route03_v4.pdf"), "my version 4")); await World.UntilAsync(() => owner.Reader.Files.Items.Count > 0, "its file"); var item = owner.Reader.Files.Items[0];
            var saved = await During(() => owner.Reader.Files.SaveAsync(item), bar => { if (bar.Folder == null) return false; World.Click(bar.Accept); return true; }); await saved.Got;
            suite.Equal(Mail.Hash(await item.Bytes(default)), Mail.Hash(File.ReadAllBytes(Path.Combine(inner, item.Name))), "Save as on an attachment writes that file there, byte for byte");

            var letter = owner.Row(x => x.Outgoing && x.AttachmentNames.Contains("Cove_AR26_Route03_v4.pdf"), "my version 4");
            foreach (var end in new[] { ".pdf", ".txt" })
            {
                string made = Path.Combine(inner, "Kept message" + end); var kept = await During(() => Commands.SaveAsync(owner, [letter.Row]), bar => { if (bar.Folder == null) return false; bar.Box.Text = "Kept message" + end; World.Click(bar.Accept); return true; }); await kept.Got;
                var bytes = File.Exists(made) ? File.ReadAllBytes(made) : [];
                if (end == ".pdf") suite.Check(bytes.Length > 5000 && bytes.AsSpan().StartsWith("%PDF-"u8) && !Application.Current.Windows.OfType<PrintWindow>().Any(), "an email saved as a PDF is one, and the page it was made from is gone", $"{bytes.Length} bytes");
                else { var text = Encoding.UTF8.GetString(bytes); suite.Check(text.Contains("From: ", StringComparison.Ordinal) && text.Contains("Subject: ", StringComparison.Ordinal) && text.Contains("Cove_AR26_Route03_v4.pdf", StringComparison.Ordinal) && !text.Contains("<div", StringComparison.Ordinal) && text.Length > 200, "and one saved as text has its header and its words", text[..Math.Min(300, text.Length)]); }
            }

            foldera.Answers = false; one = await During(() => Save("a.txt"), null); suite.Check(one.Windows && one.Got == null, "when Quick Picker doesn't come, Windows' own Save as is shown", $"{one.Took} ms");
            many = await During(() => FilePick.Folder(owner, "Save all attachments"), null); suite.Check(many.Windows && many.Got == null, "and so is its choice of a folder", $"{many.Took} ms");
        }
        finally { QuickPick.Stand = null; QuickPick.Answer = 6000; Correspo.Shell.Dialog.Answer = null; }
        await World.UntilAsync(() => Dialog() == 0 && !Application.Current.Windows.OfType<FolderBar>().Any(), "every dialog and row to be gone", 10);
    }
}