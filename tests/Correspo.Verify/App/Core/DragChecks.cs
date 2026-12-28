using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>A file dragged out of an email with the mouse itself, into another window. The text of an email is drawn by another program, so only a real mouse shows whether Windows lets Correspo take over from it.
/// It needs the real screen for a few seconds.</summary>
sealed class DragChecks : IChecks
{
    public string Area => "Dragging by hand";
    public int Minimum => 1;
    public int Order => 27;

    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out System.Drawing.Point at);
    [DllImport("user32.dll")] static extern void mouse_event(int flags, int x, int y, int data, nint extra);
    [DllImport("user32.dll")] static extern nint OpenInputDesktop(int flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern nint GetThreadDesktop(uint thread);
    [DllImport("user32.dll")] static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformation(nint of, int which, char[] text, int size, out int needed);
    static string NameOf(nint desktop) { var text = new char[128]; return desktop != 0 && GetUserObjectInformation(desktop, 2, text, 256, out _) ? new string(text).TrimEnd('\0') : ""; }
    static bool Real() { nint input = OpenInputDesktop(0, false, 1); try { return NameOf(input) is { Length: > 0 } name && name == NameOf(GetThreadDesktop(GetCurrentThreadId())); } finally { if (input != 0) CloseDesktop(input); } }

    /// <summary>Press, move in steps as a hand does, let go. Not on the window's own thread, which is busy with the drag meanwhile.</summary>
    /// <param name="then">Where it goes on to after it was held for a while.</param>
    static Task HandAsync(Point from, Point to, int holding = 0, Point? then = null) => Task.Run(() =>
    {
        SetCursorPos((int)from.X, (int)from.Y); Thread.Sleep(150); mouse_event(2, 0, 0, 0, 0); Thread.Sleep(60);
        for (int i = 1; i <= 30; i++) { SetCursorPos((int)(from.X + (to.X - from.X) * i / 30), (int)(from.Y + (to.Y - from.Y) * i / 30)); mouse_event(1, 0, 0, 0, 0); Thread.Sleep(i < 5 ? 40 : 16); }
        Thread.Sleep(250 + holding);
        if (then is { } on) for (int i = 1; i <= 25; i++) { SetCursorPos((int)(to.X + (on.X - to.X) * i / 25), (int)(to.Y + (on.Y - to.Y) * i / 25)); mouse_event(1, 0, 0, 0, 0); Thread.Sleep(i == 25 ? 300 : 16); }
        mouse_event(4, 0, 0, 0, 0); Thread.Sleep(100);
    });

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "drag-hand", prefs: p => p.Theme = "Light"); var main = w.Main; var reader = main.Reader; var body = reader.Body;
        byte[] proof = Samples.Noise(9_001, 3), own = Samples.Noise(5_003, 4); const string topic = "Lettering for the drag";
        await main.NavigateAsync(new Place(ListScope.Latest));
        async Task<MessageHeader> Arrived(string from) { await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject.Contains(topic, StringComparison.Ordinal) && r.Header.From.Same(from)), "the email", 20); return main.Row(h => h.Subject.Contains(topic, StringComparison.Ordinal) && h.From.Same(from), topic).Header; }
        await w.PostAsync(ChainFileChecks.Letter(Mail.Dana, topic, "<p>The proofs.</p>", null, ("Proof sheet.pdf", proof))); var first = await Arrived(Mail.Dana);
        await w.PostAsync(ChainFileChecks.Letter(Mail.Tom, "RE: " + topic, "<p>All agreed.</p>" + ChainFileChecks.Head($"Dana &lt;{Mail.Dana}&gt;", ChainFileChecks.Us(first.Sent.LocalDateTime), topic), first.InternetMessageId, ("Own notes.pdf", own))); await Arrived(Mail.Tom);
        await main.OpenAsync(main.Row(h => h.Subject == "RE: " + topic && h.From.Same(Mail.Tom), "the answer")); await World.UntilAsync(() => reader.QuotedFiles.Any(q => q.Names.Count > 0), "the files of the older email"); await World.SettleAsync(500);

        // A file that comes only after the button was let go: Windows would drag it on with nobody holding it. It is said that it is there, and nothing hangs.
        int asked = 0; var late = reader.Files.Items[0] with { Name = "Late.pdf", Bytes = async _ => { asked++; await Task.Delay(600); return own; } };
        var drag = reader.Files.DragAsync(body, late); await World.UntilAsync(() => drag.IsCompleted, "the late file", 8); await World.SettleAsync(100); suite.Check(asked == 1 && Writing.Words(main).Contains("Late.pdf is here now. Drag it once more.", StringComparison.Ordinal), "a file that arrives after the mouse was let go says so and isn't dragged by nobody", $"asked {asked}");
        if (!Real()) { suite.Untested("a file is dragged out of an email with the mouse", "It needs the real screen: Verify.ps1 -Visible -Area \"Dragging by hand\"."); return; }

        // Where the files are to land: a window of its own beside the email.
        var got = new List<byte[]>(); var names = new List<string>(); int over = 0;
        // It belongs to the main window, so the first press can't push it behind that.
        var target = new Window { Owner = main, Title = "Drop here", Width = 260, Height = 200, Topmost = true, ShowActivated = false, ShowInTaskbar = false, AllowDrop = true, WindowStyle = WindowStyle.ToolWindow, Content = new TextBlock { Text = "Drop here", Margin = new(20) }, Background = System.Windows.Media.Brushes.White };
        target.DragOver += (_, e) => { over++; e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        target.Drop += (_, e) => { foreach (var path in (string[])e.Data.GetData(DataFormats.FileDrop)!) { names.Add(Path.GetFileName(path)); got.Add(File.ReadAllBytes(path)); } };
        main.Topmost = true; var corner = main.PointToScreen(new(main.ActualWidth - 300, main.ActualHeight - 260)); double scale = System.Windows.Media.VisualTreeHelper.GetDpi(main).DpiScaleX; target.Left = corner.X / scale; target.Top = corner.Y / scale; target.Show(); await World.SettleAsync(300);
        GetCursorPos(out var before);
        try
        {
            var to = target.PointToScreen(new(130, 100));
            var at = JsonSerializer.Deserialize<double[]>(await body.CoreWebView2!.ExecuteScriptAsync("(() => { const r = document.querySelector('[data-quoted] a[data-file]').getBoundingClientRect(); return [r.x + r.width / 2, r.y + r.height / 2] })()"))!;
            await HandAsync(body.PointToScreen(new(at[0], at[1])), to); await World.SoonAsync(() => got.Count > 0);
            suite.Check(got.Count == 1 && got[0].SequenceEqual(proof) && names[0].Contains("Proof sheet", StringComparison.Ordinal), "a file is dragged out of an email with the mouse", $"{got.Count} dropped, {over} times over the window, {string.Join(",", names)}");
            suite.Check(body.Shown == reader.Row!.Key && Mouse.LeftButton == MouseButtonState.Released, "and the email is as it was before");
            // Over a tab: the draft behind it comes up while the file is held, and gets it. The way goes from the email to the tab and on into the page of the draft.
            World.Click(main.CommandButton(MailCommand.New)); var draft = await main.ComposerAsync(); draft.SubjectBox.Text = "For the proofs"; await World.SettleAsync(300); var tab = main.Drafts.Single().Tab; World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(600);
            var held = World.All<Button>(reader.Files).First(b => b.IsVisible && b.ActualWidth > 60); var way = new List<string>(); void See(string what) { if (way.LastOrDefault() != what) way.Add(what); }
            tab.PreviewDragEnter += (_, _) => See("over the tab"); draft.PreviewDragEnter += (_, _) => See("over the draft"); draft.PreviewDrop += (_, _) => See("let go on the draft"); draft.Editor.FilesDropped += f => See("let go in the text"); draft.IsVisibleChanged += (_, _) => See(draft.IsVisible ? "the draft is up" : "the draft is gone"); main.PreviewDragOver += (_, e) => { if (!tab.IsMouseOver) See("elsewhere"); };
            await HandAsync(held.PointToScreen(new(held.ActualWidth / 3, held.ActualHeight / 2)), tab.PointToScreen(new(40, tab.ActualHeight / 2)), 700, main.PointToScreen(new(main.ActualWidth - 420, main.ActualHeight - 160)));
            await World.SoonAsync(() => World.All<AttachmentStrip>(draft).Any(a => a.Items.Count > 0)); suite.Check(main.Compose == draft && World.All<AttachmentStrip>(draft).Single().Items is [{ Name: "Own notes.pdf" }], "a file carried over a tab opens the draft behind it and is dropped there", string.Join(", ", way.Concat(World.All<AttachmentStrip>(draft).Single().Items.Select(i => i.Name))));
            await main.CloseDraftAsync(main.Drafts.Single()); await World.SettleAsync(500);
            // A drag that ends where it began changes nothing, and the next press is an ordinary one.
            got.Clear(); names.Clear(); over = 0; var chip = World.All<Button>(reader.Files).First(b => b.IsVisible && b.ActualWidth > 60); await HandAsync(chip.PointToScreen(new(chip.ActualWidth / 3, chip.ActualHeight / 2)), to); await World.SoonAsync(() => got.Count > 0);
            suite.Check(got.Count == 1 && got[0].SequenceEqual(own), "a file of the email itself is dragged in the same way", $"{got.Count} dropped, {over} times over the window, {string.Join(",", names)}");
        }
        finally { SetCursorPos(before.X, before.Y); target.Close(); main.Topmost = false; }
    }
}
