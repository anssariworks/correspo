using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Correspo.Shell;
using Correspo.Surface;
using MimeKit;

namespace Correspo.Verify;

/// <summary>Drives the tool windows through their own controls and sends real mail between the fictional people.</summary>
static class ToolBench
{
    public const string Sam = "sam.haddad@northline.example", Tom = "tom.ellery@northline.example", Priya = "priya.raman@northline.example", Nadia = "nadia.khoury@northline.example", Omar = "omar.nasser@northline.example",
        Dana = "dana.whitfield@cove.example", Marcus = "marcus.oyelaran@cove.example", Jonas = "jonas@weberstudio.example", Leen = "leen@qasim-translation.example", Team = "team@northline.example";
    static int number;

    // ---- Mail --------------------------------------------------------------------------------------------------------

    static string NameOf(string address) => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(address[..address.IndexOf('@')].Replace('.', ' '));
    static MailAddress[] People(string list) => [.. list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(a => new MailAddress(NameOf(a), a))];
    public static async Task<MessageKey> SendAsync(this World w, string from, string to, string subject, string body = "Hello", string cc = "", DateTimeOffset? defer = null, Action<MimeMessage>? shape = null)
    {
        using var mime = new MimeMessage { Subject = subject, Date = w.Clock.GetUtcNow(), MessageId = $"tools.{Guid.NewGuid():N}.{++number}@{from[(from.IndexOf('@') + 1)..]}", Body = new TextPart("plain") { Text = body } };
        mime.From.Add(new MailboxAddress(NameOf(from), from));
        foreach (var p in People(to)) mime.To.Add(new MailboxAddress(p.Name, p.Address));
        foreach (var p in People(cc)) mime.Cc.Add(new MailboxAddress(p.Name, p.Address));
        shape?.Invoke(mime);
        using var bytes = new MemoryStream(); mime.WriteTo(bytes);
        await using var session = w.Service.Connect(from);
        var result = await session.SubmitAsync(new(from, Guid.NewGuid().ToString("N"), new(NameOf(from), from), People(to), People(cc), [], bytes.ToArray(), mime.MessageId, defer), default);
        return result is { Outcome: SubmitOutcome.Accepted, SentItem: { } key } ? key : throw new InvalidOperationException("The practice service refused the message: " + result.Message);
    }
    /// <summary>Copies of one subject that a mailbox really holds, apart from what its owner sent.</summary>
    public static List<Correspo.Controlled.StoredItem> Held(this World w, string account, string subject) =>
        w.Service.Inspect(account).Where(i => i.Folder.Kind is not (FolderKind.Sent or FolderKind.Outbox or FolderKind.Drafts) && Parse(i).Subject == subject).ToList();
    public static MimeMessage Parse(Correspo.Controlled.StoredItem item) => MimeMessage.Load(new MemoryStream(item.Mime));
    public static async Task MarkReadAsync(this World w, string account, string subject)
    {
        await using var session = w.Service.Connect(account);
        await session.ApplyAsync(new MailChange.SetUnread(w.Held(account, subject).Select(i => i.Key).ToList(), false), default);
    }
    public static async Task<MessageHeader> HeaderAsync(this World w, MessageKey key)
    {
        await foreach (var page in w.Desk.Work.Provider.SyncAsync(key.Account, null, default)) if (page.Upserts.FirstOrDefault(h => h.Key == key) is { } h) return h;
        throw new InvalidOperationException("The message is not in the mailbox");
    }
    public static async Task<MessageRow> RowAsync(this World w, MessageKey key)
    {
        MessageHeader? found = null; var limit = DateTime.UtcNow.AddSeconds(15 * Suite.Patience);
        while ((found = await w.Desk.Work.Mailbox.HeaderAsync(key, default)) == null) { if (DateTime.UtcNow > limit) throw new TimeoutException("The message never reached the index"); await Task.Delay(40); }
        return new MessageRow(found, await w.Desk.Work.Mailbox.SubjectOfAsync(key, default) ?? "", found.Subject);
    }
    public static async Task PassAsync(this World w, TimeSpan time) { w.Clock.Advance(time); await w.Service.AdvanceAsync(); await World.SettleAsync(150); }

    // ---- Windows and controls ----------------------------------------------------------------------------------------

    /// <summary>Starts something that may open a modal window, and returns that window once it is on screen.</summary>
    public static async Task<T> OpenAsync<T>(Action start) where T : Window
    {
        var before = Application.Current.Windows.OfType<T>().ToHashSet();
        _ = Application.Current.Dispatcher.InvokeAsync(start);
        T? window = null;
        await World.UntilAsync(() => (window = Application.Current.Windows.OfType<T>().FirstOrDefault(x => !before.Contains(x) && x.IsLoaded)) != null, typeof(T).Name);
        await World.SettleAsync(120);
        return window!;
    }
    public static async Task ClosedAsync(Window window) { await World.UntilAsync(() => !window.IsLoaded || !window.IsVisible, "the window to close: " + window.Title); await World.SettleAsync(120); }
    public static Button Named(this DependencyObject root, string id) => World.ById<Button>(root, id);
    public static void Press(this DependencyObject root, string id) => World.Click(root.Named(id));
    public static void Toggle(ToggleButton box) => ((IToggleProvider)new CheckBoxAutomationPeer((CheckBox)box).GetPattern(PatternInterface.Toggle)).Toggle();
    public static void Choose(RadioButton button) => ((ISelectionItemProvider)new RadioButtonAutomationPeer(button).GetPattern(PatternInterface.SelectionItem)).Select();
    /// <summary>Clicks a segment as a mouse does: it becomes checked first and then reports the click.</summary>
    public static void Pick(SlidingSelector selector, int part) { selector.Part(part).IsChecked = true; World.Click(selector.Part(part)); }
    public static void Pick(this MenuItem item) => World.Click(item);
    /// <summary>An entry of a menu, also one in a submenu.</summary>
    public static MenuItem Entry(IEnumerable<Control> menu, string id) => Entries(menu).First(m => AutomationProperties.GetAutomationId(m) == id);
    static IEnumerable<MenuItem> Entries(IEnumerable<Control> menu) => menu.OfType<MenuItem>().SelectMany(m => Entries(m.Items.OfType<Control>()).Prepend(m));
    public static string Help(FrameworkElement e) => e.ToolTip as string ?? "";
    public static string Text(this DependencyObject root) => string.Join("\n", World.All<TextBlock>(root).Where(t => t.IsVisible).Select(t => t.Text));
    public static async Task TypeAsync(MailEditorView editor, string text)
    {
        await editor.CoreWebView2!.ExecuteScriptAsync("document.execCommand('selectAll')");
        await editor.CoreWebView2!.ExecuteScriptAsync($"document.execCommand('insertText', false, {JsonSerializer.Serialize(text)})");
        await World.SettleAsync(120);
    }

    /// <summary>Visible controls and lines of text that stick out of the window or out of the area that should show them whole.</summary>
    public static List<string> Clipped(FrameWindow window)
    {
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content; var bounds = new Rect(-1, -1, content.ActualWidth + 2, content.ActualHeight + 2); var bad = new List<string>();
        foreach (var e in World.All<FrameworkElement>(content).Where(e => e.IsVisible && e.ActualWidth > 0 && e is Button or TextBox or ComboBox or CheckBox or RadioButton or DatePicker))
        {
            // Content that scrolls may lie outside for the moment.
            bool scrolls = false; for (var view = UI.Ancestor<ScrollViewer>(VisualTreeHelper.GetParent(e)); view != null && !scrolls; view = UI.Ancestor<ScrollViewer>(VisualTreeHelper.GetParent(view))) scrolls = view.ScrollableHeight > 0;
            if (scrolls) continue;
            var at = e.TransformToAncestor(content).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
            if (!bounds.Contains(at)) bad.Add($"{AutomationProperties.GetName(e)} [{e.GetType().Name}] {at}");
            // A slot narrower than its content cuts it off without moving it, so every parent's clip counts too.
            for (FrameworkElement? up = e; up != null && up != content; up = VisualTreeHelper.GetParent(up) as FrameworkElement)
                if (LayoutInformation.GetLayoutClip(up) is { } clip)
                {
                    var part = up == e ? new Rect(0, 0, e.ActualWidth, e.ActualHeight) : e.TransformToAncestor(up).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
                    if (clip.Bounds.Left > part.Left + 1 || clip.Bounds.Right < part.Right - 1 || clip.Bounds.Top > part.Top + 1 || clip.Bounds.Bottom < part.Bottom - 1) { bad.Add($"{AutomationProperties.GetName(e)} is cut: {part} shown through {clip.Bounds}"); break; }
                }
        }
        return bad;
    }
    /// <summary>Interactive controls a screen reader couldn't announce.</summary>
    public static List<string> Nameless(FrameWindow window) => World.All<Control>((DependencyObject)window.Content)
        .Where(c => c is Button or TextBox or CheckBox or RadioButton or ComboBox or DatePicker or ListBox && c.IsVisible && c.TemplatedParent == null && AutomationProperties.GetName(c).Length == 0)
        .Select(c => $"{c.GetType().Name} {AutomationProperties.GetAutomationId(c)}").ToList();

    /// <summary>The same window in light and dark, then at the largest text size and the smallest window.</summary>
    public static async Task ShotsAsync(World w, Suite suite, FrameWindow window, string name, bool small = true)
    {
        void None(List<string> bad, string id) => suite.Check(bad.Count == 0, id, string.Join("; ", bad));
        // Open preferences show what is chosen in them, not what was saved, so the choice is made there too.
        void Dress(string theme) { foreach (var p in Application.Current.Windows.OfType<PreferencesWindow>()) p.Draft.Theme = theme; w.Desk.Pref.Theme = theme; w.Desk.Restyle(); }
        foreach (var theme in new[] { "Light", "Dark" })
        {
            Dress(theme); await World.ShotAsync(window, Path.Combine(suite.Evidence, $"{name}-{theme.ToLowerInvariant()}.png"));
        }
        None(Clipped(window), name + ": nothing is cut off at the normal size");
        None(Nameless(window), name + ": every control has a spoken name");
        Dress("Light"); await World.SettleAsync(200);
        if (!small) return;
        double width = window.Width, height = window.Height; bool auto = window.SizeToContent != SizeToContent.Manual;
        FrameWindow.ForcedTextScale = 2; window.Rescale();
        try
        {
            if (!auto) { window.Width = window.MinWidth; window.Height = Math.Max(window.MinHeight, SystemParameters.WorkArea.Height * .8); }
            else window.Width = Math.Min(SystemParameters.WorkArea.Width, Math.Min(width, 440) * 2);
            await World.ShotAsync(window, Path.Combine(suite.Evidence, name + "-large-text.png"));
            None(Clipped(window), name + ": nothing is cut off at 200% text in a small window");
        }
        finally { FrameWindow.ForcedTextScale = null; window.Rescale(); window.Width = width; if (!auto) window.Height = height; }
        await World.SettleAsync(80);
    }
}
