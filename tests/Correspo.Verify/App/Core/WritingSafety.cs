using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Correspo.Controlled;
using Correspo.Outgoing;
using Correspo.Shell;
using MimeKit;

namespace Correspo.Verify;

static class Writing
{
    public static string Words(DependencyObject root) => string.Join("\n", World.All<TextBlock>(root).Where(t => t.IsVisible).Select(t => t.Text));
    public static async Task<ComposeView> WriteAsync(this MainWindow main, string subject, string to = Mail.Dana)
    {
        var last = main.Compose; World.Click(main.CommandButton(MailCommand.New)); var v = await main.ComposerAsync(last);
        v.To.Add([new("", to)]); v.SubjectBox.Text = subject; await v.Editor.TypeAsync("Body of " + subject); return v;
    }
    public static DraftState? State(this World w, Guid id) => w.Desk.Work.Outbox.Pending.FirstOrDefault(p => p.Draft == id)?.State;
    /// <summary>Puts words into the page and returns at once, before the editor has reported them.</summary>
    public static Task HurryAsync(this ComposeView view, string text) => view.Editor.CoreWebView2!.ExecuteScriptAsync($"document.execCommand('insertText', false, {JsonSerializer.Serialize(text)})");
    /// <summary>Clicks an entry of the menu that opens from this button. Submenus are named with a slash.</summary>
    /// <param name="under">The button the menu hangs under, where that is another one than the one pressed.</param>
    public static async Task<List<string>> MenuAsync(Button from, string? entry, Button? under = null)
    {
        World.Click(from); ContextMenu? Open() => PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(World.All<ContextMenu>).FirstOrDefault(m => m.PlacementTarget == (under ?? from) && m.IsOpen);
        await World.UntilAsync(() => Open() != null, "the menu"); var menu = Open()!; ItemsControl at = menu; var names = new List<string>();
        foreach (var part in (entry ?? "").Split('/')) { names = at.Items.OfType<MenuItem>().Where(i => i.IsEnabled).Select(i => i.Header?.ToString() ?? "").ToList(); if (part.Length > 0 && part != "*") at = at.Items.OfType<MenuItem>().First(i => (i.Header?.ToString() ?? "") == part); }
        menu.IsOpen = false; await World.SettleAsync(60);
        if (entry != null && !entry.EndsWith('*')) _ = Application.Current.Dispatcher.InvokeAsync(() => World.Click((MenuItem)at));
        return names;
    }
    public static async Task BothAsync(Suite suite, World w, FrameWindow window, string name)
    {
        // An open Preferences window shows its own unsaved choice over the program's theme. It takes the theme for the picture too, or the picture called dark is a light one.
        var open = Application.Current.Windows.OfType<PreferencesWindow>().Where(p => p.Desk == w.Desk).Select(p => (Window: p, Was: p.Draft.Theme)).ToList();
        foreach (var theme in new[] { "Dark", "Light" }) { w.Desk.Pref.Theme = theme; foreach (var (shown, _) in open) shown.Draft.Theme = theme; w.Desk.Restyle(); await World.SettleAsync(150); await World.ShotAsync(window, Path.Combine(suite.Evidence, $"{name}-{theme.ToLowerInvariant()}.png")); }
        foreach (var (shown, was) in open) if (shown.Draft.Theme != was) { shown.Draft.Theme = was; w.Desk.Restyle(); }
    }
}

/// <summary>What is written or on its way survives looking at it, slow files, discarding and closing its window.</summary>
sealed class WritingSafety : IChecks
{
    public string Area => "Writing safety";
    public int Minimum => 29;
    public int Order => 17;

    public async Task RunAsync(Suite suite)
    {
        int asked = 0; Dialog.Answer = (_, options) => { asked++; return Math.Max(0, Array.IndexOf(options, "Close and send next time")); };
        try
        {
            await using var w = await World.OpenAsync(suite, "writing", prefs: p => p.Theme = "Light"); await w.IndexedAsync(); w.Desk.Pref.HoldSeconds = 60;
            await WaitingAsync(suite, w); w.Desk.Pref.HoldSeconds = 0;
            await FilesAsync(suite, w); await DiscardingAsync(suite, w); await WindowsAsync(suite, w);
            suite.Check(asked == 1 && Dialog.Asked.Count(a => a.Contains("lost.pdf", StringComparison.Ordinal)) == 1, "none of this asked a question, apart from the file that was lost", $"{asked}: {string.Join("; ", Dialog.Asked)}");
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors while writing");
        }
        finally { Dialog.Answer = null; ComposeView.Slow = null; }
    }

    /// <summary>Only a clear request takes a waiting message back.</summary>
    static async Task WaitingAsync(Suite suite, World w)
    {
        var main = w.Main; var other = await main.WriteAsync("Beside it"); await main.CloseDraftAsync(main.Drafts[0]); var v = await main.WriteAsync("Still waiting"); var id = v.Id; World.Click(v.SendButton);
        await World.UntilAsync(() => w.State(id) == DraftState.Queued && main.Drafts.All(d => d.Id != id), "the pause");
        await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.UntilAsync(() => main.Rows.Any(r => r.Key.IsLocalDraft && r.Key.DraftId == id), "the Drafts list"); await World.SettleAsync(500);
        var title = World.ById<TextBlock>(main, "Waiting.Title");
        suite.Check(w.State(id) == DraftState.Queued && main.Drafts.Count == 0, "opening Drafts leaves a waiting message on its way");
        main.List.SelectedItem = main.Row(h => h.Subject == "Beside it", "the other draft"); v = await main.ComposerAsync(); suite.Check(!title.IsVisible && v.Id == other.Id, "a draft beside it opens as usual, in place of the note");
        main.List.SelectedItem = main.Row(h => h.Subject == "Still waiting", "the waiting message"); await World.UntilAsync(() => title.IsVisible, "the note"); await World.SettleAsync(400);
        suite.Check(w.State(id) == DraftState.Queued && main.Compose == null, "selecting it in a list doesn't take it back either");
        suite.Equal("This message is waiting to be sent", title.Text, "the pane says where it stands"); suite.Equal("Waiting Draft", $"{main.Row(h => h.Subject == "Still waiting", "the waiting message").Stage} {main.Row(h => h.Subject == "Beside it", "the other draft").Stage}", "its row says so too, while the draft beside it stays a draft"); await Writing.BothAsync(suite, w, main, "waiting");
        await main.RefreshAsync(); await World.SettleAsync(150); suite.Check(title.IsVisible && w.State(id) == DraftState.Queued, "a refresh changes nothing about that");
        await w.Desk.DiscardAsync(other.Id); World.Click(World.ById<Button>(main, "Waiting.Edit")); v = await main.ComposerAsync(); await World.UntilAsync(() => v.Id == id && v.Ready, "the draft");
        suite.Check(w.State(id) == null && !title.IsVisible && w.Received(Mail.Dana, "Still waiting").Count == 0, "Cancel and edit takes it back and opens it");
        w.Desk.Pref.HoldSeconds = 1; World.Click(v.SendButton); await World.UntilAsync(() => w.State(id) == DraftState.Queued && main.Compose == null, "the second pause");
        await World.UntilAsync(() => main.Rows.Any(r => r.Key.IsLocalDraft && r.Key.DraftId == id) || w.State(id) == null, "its row"); main.List.SelectedItem = main.Rows.FirstOrDefault(r => r.Key.IsLocalDraft && r.Key.DraftId == id);
        await World.UntilAsync(() => w.Received(Mail.Dana, "Still waiting").Count == 1, "the delivery", 20); await World.UntilAsync(() => !title.IsVisible && main.Reader.IsVisible, "the reader"); suite.Check(true, "once it has gone the pane returns to the mail");
    }

    /// <summary>A file that takes its time is part of the message from the moment it was chosen.</summary>
    static async Task FilesAsync(Suite suite, World w)
    {
        var main = w.Main; var folder = suite.Folder("slow-files"); byte[] bytes = Encoding.UTF8.GetBytes("%PDF-1.7 slow " + new string('s', 30_000));
        string File_(string name) { var p = Path.Combine(folder, name); File.WriteAllBytes(p, bytes); return p; }
        var gate = new TaskCompletionSource(); ComposeView.Slow = _ => gate.Task;
        var v = await main.WriteAsync("Slow file"); var adding = v.AttachAsync([File_("one.pdf"), File_("two.pdf")]); World.Click(v.SendButton); await World.SettleAsync(500);
        suite.Check(Writing.Words(v).Contains("Attaching one.pdf…", StringComparison.Ordinal), "a slow file is shown while it is being attached"); await Writing.BothAsync(suite, w, main, "attaching");
        suite.Check(w.State(v.Id) == null && w.Received(Mail.Dana, "Slow file").Count == 0 && main.Compose == v, "Send waits for it");
        gate.SetResult(); await adding; await World.UntilAsync(() => w.Received(Mail.Dana, "Slow file").Count == 1, "the delivery", 20);
        var parts = w.Received(Mail.Dana, "Slow file").Single().Mime.Attachments.ToList();
        suite.Check(string.Join(",", parts.Select(p => p.ContentDisposition?.FileName)) == "one.pdf,two.pdf" && parts.All(p => p.Bytes().SequenceEqual(bytes)), "and the message arrives with both files, byte for byte, in their order", string.Join(",", parts.Select(p => p.ContentDisposition?.FileName)));

        gate = new(); v = await main.WriteAsync("Closed while attaching"); var id = v.Id; _ = v.AttachAsync([File_("three.pdf")]); World.Click(World.ById<Button>(v, "Compose.Close")); await World.SettleAsync(400);
        suite.Check(main.Drafts.Any(d => d.Id == id), "closing a draft waits too"); gate.SetResult(); await World.UntilAsync(() => main.Drafts.All(d => d.Id != id), "the close");
        suite.Equal("three.pdf", (await w.Desk.Work.Drafts.GetAsync(id, default))?.Attachments.SingleOrDefault()?.Name, "and the kept draft has the file");

        gate = new(); v = await main.WriteAsync("Lost file"); Dialog.Asked.Clear(); var lost = File_("lost.pdf"); _ = v.AttachAsync([lost]); World.Click(v.SendButton); await World.SettleAsync(100); File.Delete(lost); gate.SetResult(); await World.SettleAsync(600);
        suite.Check(w.State(v.Id) == null && w.Received(Mail.Dana, "Lost file").Count == 0 && Dialog.Asked.Count == 1 && Dialog.Asked[0].Contains("lost.pdf", StringComparison.Ordinal), "a file that can't be read stops the send, and Correspo asks what to do about it by its name", string.Join("; ", Dialog.Asked));
        suite.Check(Writing.Words(v).Contains("lost.pdf", StringComparison.Ordinal), "it stays named in the draft afterwards", Writing.Words(v));
        gate = new(); _ = v.AttachAsync([File_("endless.pdf")]); await World.SettleAsync(400); World.Click(World.ById<Button>(v, "Bar.Stop")); await World.UntilAsync(() => !Writing.Words(v).Contains("Attaching", StringComparison.Ordinal), "the stop");
        suite.Check(!v.Files.IsVisible || v.Files.Items.Count == 0, "Stop gives up on a file that never comes"); ComposeView.Slow = null;
        id = v.Id; await w.Desk.DiscardAsync(id);
    }

    /// <summary>Discarding from a list reaches the editor that has the draft open.</summary>
    static async Task DiscardingAsync(Suite suite, World w)
    {
        var main = w.Main;
        foreach (bool outside in new[] { false, true })
        {
            string where = outside ? "in its own window" : "in a tab", subject = outside ? "Thrown away outside" : "Thrown away inside";
            var v = await main.WriteAsync(subject); var id = v.Id; await v.SaveAsync();
            if (outside) { World.Click(World.ById<Button>(v, "Compose.PopOut")); await World.UntilAsync(() => w.Desk.Windows.OfType<DraftWindow>().Any(d => d.Draft == id && d.Compose.Ready), "the window"); v = w.Desk.Windows.OfType<DraftWindow>().Single().Compose; }
            MessageRow row = null!; await World.UntilAsync(() => (row = w.Main.Rows.FirstOrDefault(r => r.Key.IsLocalDraft && r.Key.DraftId == id)?.Row!) != null, "its row");
            await v.Editor.FocusAsync(false); await v.HurryAsync(" and its last words"); await w.Desk.DeleteAsync(main, [row], false); await World.SettleAsync(150);
            suite.Check(main.Drafts.All(d => d.Id != id) && w.Desk.Windows.Count == 0, $"deleting a draft that is open {where} closes it");
            await World.SettleAsync(1000); suite.Check(await w.Desk.Work.Drafts.GetAsync(id, default) == null && (await w.Desk.Work.Drafts.AllAsync(default)).All(d => d.Subject != subject), $"and no late save brings it back ({where})");
            await w.Desk.UndoAsync(); await World.UntilAsync(() => main.Compose is { Ready: true } c && c.Id == id, "Undo");
            suite.Check(main.Drafts.Count(d => d.Id == id) == 1 && (await main.Compose!.Editor.HtmlAsync()).Contains("and its last words", StringComparison.Ordinal), $"Undo opens it once, with the last words ({where})");
            await w.Desk.DiscardAsync(id); await World.UntilAsync(() => main.Drafts.All(d => d.Id != id), "the discard");
        }
    }

    static async Task WindowsAsync(Suite suite, World w)
    {
        var main = w.Main; var v = await main.WriteAsync("In a window"); var id = v.Id;
        async Task<DraftWindow> Open() { w.Desk.ComposeWindow(id); await World.UntilAsync(() => w.Desk.Windows.OfType<DraftWindow>().Any(d => d.Draft == id && d.Compose.Ready), "the window"); return w.Desk.Windows.OfType<DraftWindow>().Single(); }
        async Task Gone(string note) { await World.UntilAsync(() => w.Desk.Windows.Count == 0, note); suite.Check(World.Unhandled.Count == 0 && await w.Desk.Work.Drafts.GetAsync(id, default) != null, note); }
        World.Click(World.ById<Button>(v, "Compose.PopOut")); await World.UntilAsync(() => w.Desk.Windows.OfType<DraftWindow>().Any(d => d.Compose.Ready), "the window");
        (await Open()).Close(); await Gone("a window with nothing left to save closes");
        // The window's own button closes it, as checked above. The strip of the draft doesn't show a second one beside it.
        { var own = (await Open()).Compose; await World.SettleAsync(200); suite.Check(!World.ById<Button>(own, "Compose.Close").IsVisible && World.ById<Button>(own, "Compose.Discard").IsVisible, "in a window of its own the draft shows no close button beside the window's, and keeps Discard"); }
        var window = await Open(); var c = window.Compose; var fonts = World.ById<ComboBox>(c, "Format.Font"); var list = (Popup)((Border)c.To.Suggestions.Parent).Parent;
        fonts.IsDropDownOpen = true; bool font = c.Press(Key.Escape, 0); fonts.IsDropDownOpen = false; list.IsOpen = true; bool names = c.Press(Key.Escape, 0); list.IsOpen = false; await World.SettleAsync(150);
        suite.Check(!font && !names && w.Desk.Windows.Count == 1, "Escape belongs to an open list first"); suite.Check(c.Press(Key.Escape, 0), "and then to the draft"); await Gone("Escape closes the window and keeps the draft");
        await w.Desk.DiscardAsync(id);
    }
}

/// <summary>Switching mailboxes, closing Correspo and a refused message: nothing is lost and nothing is left behind in silence.</summary>
sealed class LeavingSafety : IChecks
{
    public string Area => "Leaving safely";
    public int Minimum => 25;
    public int Order => 17;

    public async Task RunAsync(Suite suite)
    {
        var asked = new List<(string Title, string[] Options)>(); Func<string[], int> answer = o => Array.IndexOf(o, "Close and send next time") is >= 0 and var i ? i : throw new InvalidOperationException("An unexpected question");
        Dialog.Answer = (title, options) => { asked.Add((title, options)); return answer(options); };
        try
        {
            string profile; Guid refused;
            var w = await World.OpenAsync(suite, "leaving", prefs: p => p.Theme = "Light");
            await using (w)
            {
                profile = w.Profile; await w.IndexedAsync();
                refused = await RefusedAsync(suite, w);
                suite.Equal(0, asked.Count, "a refusal asks nothing");
                suite.Equal(0, World.Unhandled.Count, "no unhandled errors after a refusal");
            }
            w = await World.OpenAsync(suite, "leaving", profile);
            await using (w)
            {
                var main = w.Main; await w.IndexedAsync(); var action = World.ById<Button>(main, "Status.CancelSend");
                suite.Check(Writing.Words(main).Contains("1 message was not sent", StringComparison.Ordinal) && action.IsVisible, "after a restart the window still says that a message was not sent");
                World.Click(action); var v = await main.ComposerAsync(); await World.UntilAsync(() => v.Id == refused && v.Ready, "the refused draft"); suite.Check(true, "its button opens exactly that draft");
                World.Click(v.SendButton); await World.UntilAsync(() => w.Received(Mail.Dana, "Refused").Count == 1 && w.State(refused) == null, "the second attempt", 20); await World.SettleAsync(200);
                suite.Check(!action.IsVisible && !Writing.Words(main).Contains("not sent", StringComparison.Ordinal), "sending it clears the warning");
                await SwitchingAsync(suite, w, asked, a => answer = a);
                suite.Equal(0, World.Unhandled.Count, "no unhandled errors while switching"); answer = _ => 0;
            }
            await ClosingAsync(suite, asked, a => answer = a);
        }
        finally { Dialog.Answer = null; }
    }

    static async Task<Guid> RefusedAsync(Suite suite, World w)
    {
        var main = w.Main;
        {
            // A refusal is said across the window, with its reason and with what can be done, not only in a corner of the status line.
            w.Service.Faults.RejectNext("The mailbox is over its sending limit."); var once = await main.WriteAsync("Refused once"); var first = once.Id; World.Click(once.SendButton);
            await World.UntilAsync(() => w.State(first) == DraftState.Failed, "the first refusal", 20); await World.SettleAsync(250);
            var bar = World.ById<FrameworkElement>(main, "Unsent"); var words = string.Join(" ", World.All<TextBlock>(bar).Where(t => t.IsVisible).Select(t => t.Text));
            Button? Do(string name) => World.All<Button>(bar).FirstOrDefault(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Bar." + name);
            suite.Check(bar.IsVisible && bar.ActualWidth > main.ActualWidth - 40 && words.Contains("1 message was not sent", StringComparison.Ordinal) && words.Contains("over its sending limit", StringComparison.Ordinal) && Do("Open draft") != null && Do("Try again") != null,
                "A message that was not sent is said in a bar across the window, with the reason and with Open draft and Try again", $"{bar.ActualWidth:0} of {main.ActualWidth:0}: {words}");
            if (Do("Try again") is { } again) World.Click(again);
            await World.UntilAsync(() => w.Received(Mail.Dana, "Refused once").Count == 1 && w.State(first) == null, "the second attempt from the bar", 20); await World.SettleAsync(250);
            suite.Check(!bar.IsVisible && !Writing.Words(main).Contains("not sent", StringComparison.Ordinal), "Try again sends it, and the bar goes when nothing is left unsent");
        }
        w.Service.Faults.RejectNext("The mailbox is over its sending limit."); var v = await main.WriteAsync("Refused"); var id = v.Id; World.Click(v.SendButton);
        await World.UntilAsync(() => w.State(id) == DraftState.Failed, "the refusal", 20); await World.SettleAsync(200); w.Desk.Say("Something else happened");
        suite.Check(Writing.Words(main).Contains("1 message was not sent", StringComparison.Ordinal), "a refusal stays on screen after other notices"); await Writing.BothAsync(suite, w, main, "not-sent");
        var before = main.Place; await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); suite.Equal("Not sent", main.Rows.FirstOrDefault(r => r.Key.IsLocalDraft && r.Key.DraftId == id)?.Stage, "its row in Drafts says it was not sent"); await main.NavigateAsync(before);
        return id;
    }

    /// <summary>Everything typed goes into the mailbox it was written in, even while the next one is opening.</summary>
    static async Task SwitchingAsync(Suite suite, World w, List<(string Title, string[] Options)> asked, Action<Func<string[], int>> answer)
    {
        var main = w.Main; var first = w.Desk.Work; var gate = new TaskCompletionSource(); var opened = new List<Workspace>(); string root = suite.Folder("second");
        w.Desk.Opening = async kind =>
        {
            var service = await Task.Run(() => PracticeWorld.CreateAsync(Path.Combine(root, "service"), w.Clock)); var next = await Task.Run(() => Workspace.OpenAsync(root, kind, service, service.Connect(), w.Clock, default));
            opened.Add(next); await gate.Task; return next;
        };
        var a = await main.WriteAsync("Outside"); World.Click(World.ById<Button>(a, "Compose.PopOut")); await World.UntilAsync(() => w.Desk.Windows.OfType<DraftWindow>().Any(d => d.Compose.Ready), "the window"); a = w.Desk.Windows.OfType<DraftWindow>().Single().Compose;
        var b = await main.WriteAsync("Inside one"); var c = await main.WriteAsync("Inside two"); var views = new[] { a, b, c };

        // Refused twice: by a message on its way, and by a window that stays.
        w.Desk.Pref.HoldSeconds = 60; var held = await main.WriteAsync("Held"); var heldId = held.Id; World.Click(held.SendButton); await World.UntilAsync(() => w.State(heldId) == DraftState.Queued && main.Drafts.All(d => d.Id != heldId), "the pause"); w.Desk.Pref.HoldSeconds = 0;
        gate.SetResult(); asked.Clear(); answer(o => Array.IndexOf(o, "Stay in this mailbox")); await main.SwitchAsync("second");
        suite.Check(w.Desk.Work == first && asked is [("A message has not been sent yet", _)] && w.State(heldId) == DraftState.Queued, "a message still in the Outbox is asked about before the mailbox changes", string.Join(" | ", asked.Select(x => x.Title)));
        await w.Desk.DiscardAsync(heldId); asked.Clear();
        var stubborn = new Dialog(main, "Stays") { ShowActivated = false }; bool stay = true; stubborn.Closing += (_, e) => e.Cancel = stay; w.Desk.Windows.Add(stubborn); stubborn.Closed += (_, _) => w.Desk.Windows.Remove(stubborn); stubborn.Show();
        await main.SwitchAsync("second"); suite.Check(w.Desk.Work == first && opened.All(o => o.Life.IsCancellationRequested) && views.All(v => v.IsEnabled && v.Editor.Visibility == Visibility.Visible), "a window that stays keeps the mailbox, and every draft can be written on"); stay = false; stubborn.Close();

        gate = new(); var switching = main.SwitchAsync("second"); await World.UntilAsync(() => opened.Count == 3, "the next mailbox", 30);
        foreach (var v in views) { await v.Editor.FocusAsync(false); await v.HurryAsync(" typed while it opened"); }
        gate.SetResult(); await switching; await main.Ready; await World.SettleAsync(1500); var second = w.Desk.Work;
        suite.Check(second == opened[^1] && second.Kind == "second" && first.Life.IsCancellationRequested, "then the mailbox changes");
        suite.Check(w.Desk.Windows.Count == 0 && main.Drafts.Count == 0 && main.Compose == null, "no draft of the earlier mailbox is still open");
        suite.Equal(0, (await second.Drafts.AllAsync(default)).Count, "none of them reached the new mailbox"); suite.Equal(0, asked.Count, "nothing needed asking");
        using (var store = new DraftStore(Path.Combine(first.Root, "drafts"), w.Clock))
        {
            var all = await store.AllAsync(default); string Text(string subject) => string.Join("\n", all.Where(d => d.Subject == subject).Select(d => d.Html));
            foreach (var subject in new[] { "Outside", "Inside one", "Inside two" }) suite.Check(all.Count(d => d.Subject == subject) == 1 && Text(subject).Contains("typed while it opened", StringComparison.Ordinal), $"“{subject}” is complete in its own mailbox", Text(subject));
        }
    }

    static async Task ClosingAsync(Suite suite, List<(string Title, string[] Options)> asked, Action<Func<string[], int>> answer)
    {
        string profile; asked.Clear(); int turn = 0;
        var w = await World.OpenAsync(suite, "closing", prefs: p => p.HoldSeconds = new Settings().HoldSeconds);
        await using (w)
        {
            profile = w.Profile; var main = w.Main; await w.IndexedAsync(); var v = await main.WriteAsync("Just in time"); var id = v.Id; w.Desk.Pref.HoldSeconds = Math.Max(3, w.Desk.Pref.HoldSeconds);
            World.Click(v.SendButton); await World.UntilAsync(() => w.State(id) == DraftState.Queued, "the pause");
            answer(o => Array.IndexOf(o, "Keep Correspo open")); bool gone = await main.CloseAsync();
            suite.Check(!gone && main.IsVisible && w.State(id) == DraftState.Queued && asked is [("A message has not been sent yet", { Length: 3 })], "closing asks about a message that hasn't left yet");
            // Waiting, then asking again, then waiting after all.
            asked.Clear(); answer(o => turn++ == 0 ? 0 : Array.IndexOf(o, "Wait and send")); var closing = main.CloseAsync(); await World.UntilAsync(() => asked.Count == 1, "the question"); await World.SettleAsync(100);
            suite.Check(!await main.CloseAsync(), "a second attempt doesn't close past the wait"); await World.UntilAsync(() => asked.Count == 2 || closing.IsCompleted, "the question again"); suite.Equal(2, asked.Count, "it brings the question back");
            suite.Check(await closing, "Wait and send closes by itself afterwards"); main.Close(); asked.Clear();
        }
        w = await World.OpenAsync(suite, "closing", profile, prepare: s => s.Faults.Offline = true);
        await using (w)
        {
            suite.Equal(1, w.Received(Mail.Dana, "Just in time").Count, "and the message had gone before the window closed");
            w.Service.Faults.Offline = false; await w.IndexedAsync(); var main = w.Main;
            var v = await main.WriteAsync("Next week"); var id = v.Id; await v.SaveAsync(); await w.Desk.Work.Drafts.SaveAsync((await w.Desk.Work.Drafts.GetAsync(id, default))! with { DeferUntil = w.Clock.GetUtcNow().AddDays(7) }, default); await w.Desk.Work.Outbox.QueueAsync(id, TimeSpan.Zero, default);
            await World.UntilAsync(() => w.Desk.Work.Outbox.Pending.Any(p => p.Draft == id && p.Scheduled), "the schedule", 20); asked.Clear(); answer(_ => throw new InvalidOperationException("Nothing to ask"));
            suite.Check(await main.CloseAsync() && asked.Count == 0, "a message the service has scheduled needs no question"); main.Close();
        }
    }
}

/// <summary>What goes along with a message: pictures, forwarded emails, attached emails and the format it is sent in.</summary>
sealed class WritingParts : IChecks
{
    public string Area => "Message parts";
    public int Minimum => 18;
    public int Order => 18;

    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    static List<MimePart> Pictures(MimeMessage m) => m.BodyParts.OfType<MimePart>().Where(p => p.ContentType.MediaType == "image").ToList();

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "parts", prefs: p => { p.Theme = "Light"; p.MarkRead = MarkRead.Never; }); var main = w.Main; await w.IndexedAsync(); var work = w.Desk.Work;
        async Task Deliver(ComposeView v, string subject, string to = Mail.Dana) { World.Click(v.SendButton); await World.UntilAsync(() => w.Received(to, subject).Count > 0, subject, 20); }

        // ---- A picture whose id the text spells with an escape ----
        var last = main.Compose;
        await w.Desk.ComposeAsync(main, ComposeMode.New, null, Mail.Sam, adjust: async d => d with
        {
            To = [new("", Mail.Dana)], Subject = "Escaped picture", Html = "<div>Logo <img src=\"cid:logo%40brand.example\" alt=\"Logo\"></div>",
            Attachments = [await work.Drafts.AttachBytesAsync("logo.png", "image/png", Png, true, "logo@brand.example", default), await work.Drafts.AttachBytesAsync("removed.png", "image/png", [.. Png, 0], true, "removed@brand.example", default)]
        });
        var v = await main.ComposerAsync(last); await v.Editor.TypeAsync("See the "); await Deliver(v, "Escaped picture"); var got = w.Received(Mail.Dana, "Escaped picture").Single().Mime;
        suite.Check(Pictures(got) is [var p] && p.Bytes().SequenceEqual(Png), "a picture whose id is spelled with an escape arrives", Pictures(got).Count + " pictures");
        suite.Check(Pictures(got) is [var one] && Uri.UnescapeDataString(got.HtmlBody ?? "").Contains("cid:" + one.ContentId, StringComparison.Ordinal), "and the text shows it");
        suite.Check(!got.BodyParts.OfType<MimePart>().Any(x => x.FileName == "removed.png"), "a picture deleted from the text doesn't travel along unseen");

        // ---- Forward as attachment with a signature that has pictures ----
        w.Desk.Pref.PracticeSigned = false; await w.Desk.SignPracticeAsync(work);
        await main.SubjectAsync("route 03", Mail.Route); var row = main.Row(h => h.From.Address == Mail.Dana, "Dana"); await main.OpenAsync(row); last = main.Compose;
        await Commands.RunAsync(main, MailCommand.ForwardAsAttachment, [row.Row]); v = await main.ComposerAsync(last); await World.SettleAsync(200);
        string sizes = await v.Editor.ScriptAsync("[...document.querySelectorAll('[data-signature] img')].map(i => i.naturalWidth).join(' ')");
        suite.Check(sizes.Length > 0 && !sizes.Split(' ').Contains("0"), "Forward as attachment shows the signature's pictures", sizes);
        suite.Equal(1, v.Files.Items.Count, "beside the email it forwards"); v.To.Add([new("", Mail.Dana)]); v.SubjectBox.Text = "Forwarded with a signature"; await Deliver(v, "Forwarded with a signature");
        got = w.Received(Mail.Dana, "Forwarded with a signature").Single().Mime; suite.Check(Pictures(got).Count == sizes.Split(' ').Length && got.Attachments.OfType<MessagePart>().Count() == 1, "and both arrive", $"{Pictures(got).Count} pictures");
        w.Desk.Pref.Signatures.Clear();

        // ---- Attaching an email to the reply that is being written ----
        await main.OpenAsync(row); World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); v = await main.ComposerAsync(last); await v.Editor.TypeAsync("Here is that email."); var id = v.Id;
        await Writing.MenuAsync(World.ById<Button>(v, "Compose.Options"), "Attach an email…"); Dialog? Picker() => w.Main.OwnedWindows.OfType<Dialog>().FirstOrDefault(d => d.Title == "Attach an email");
        await World.UntilAsync(() => Picker() is { IsLoaded: true }, "the picker"); var pick = Picker()!; var list = World.ById<ListBox>(pick, "Pick.List"); await World.UntilAsync(() => list.Items.Count > 5, "the latest mail");
        suite.Check(list.Items.Count > 5 && list.SelectedIndex == 0, "the picker starts with the latest mail"); await Writing.BothAsync(suite, w, pick, "attach-email");
        World.ById<TextBox>(pick, "Pick.Query").Text = "from:jonas weber"; await World.UntilAsync(() => list.Items.Count > 0 && list.Items.Cast<ListBoxItem>().All(i => ((MessageRow)i.Tag).Header.From.Address == Mail.Jonas), "the search"); suite.Check(true, "and finds mail with the usual search words");
        var chosen = (MessageRow)((ListBoxItem)list.Items[0]).Tag; World.Click(World.ById<Button>(pick, "Dialog.Attach")); await World.UntilAsync(() => v.Files.Items.Count == 1, "the attached email");
        suite.Check(main.Compose == v && v.Id == id && v.IsVisible, "the reply is still the one on screen");
        string reply = v.SubjectBox.Text; await Deliver(v, reply); await World.UntilAsync(() => w.Received(Mail.Dana, reply).Any(m => m.Mime.Attachments.Any()), "the reply", 20);
        var inside = w.Received(Mail.Dana, reply).Last().Mime.Attachments.OfType<MessagePart>().SingleOrDefault()?.Message; var source = Mail.Parse(w.Service.Inspect(chosen.Key.Account).Single(i => i.Key == chosen.Key).Mime);
        suite.Check(inside != null && inside.MessageId == source.MessageId && inside.Subject == source.Subject && inside.HtmlBody == source.HtmlBody, "the recipient gets exactly the chosen email", inside?.Subject);

        // ---- Only formats that exist, and plain text says what it leaves out ----
        v = await main.WriteAsync("Format"); var options = World.ById<Button>(v, "Compose.Options"); var formats = await Writing.MenuAsync(options, "Format/*");
        suite.Equal("HTML,Plain text", string.Join(",", formats), "the menu offers only formats a message is really sent in"); await main.CloseDraftAsync(main.Drafts.First(d => d.View == v));
        foreach (var format in formats)
        {
            string subject = "Sent as " + format; v = await main.WriteAsync(subject); options = World.ById<Button>(v, "Compose.Options"); await v.Editor.ExecAsync(Correspo.Surface.EditorCommand.InsertTable, "2x2");
            await Writing.MenuAsync(options, "Format/" + format); await World.SettleAsync(150); bool plain = format == "Plain text", says = Writing.Words(v.Bars).Contains("will be sent as plain text", StringComparison.Ordinal);
            suite.Check(says == plain, $"{format}: the composer {(plain ? "says that formatting is left out" : "needs no warning")}");
            if (plain)
            {
                await Writing.BothAsync(suite, w, main, "plain-text"); World.Click(World.ById<Button>(v, "Bar.Use HTML")); await v.SaveAsync();
                suite.Check(v.Draft!.Format == BodyFormat.Html && v.Draft.Html.Contains("<table", StringComparison.OrdinalIgnoreCase) && !Writing.Words(v.Bars).Contains("plain text", StringComparison.Ordinal), "Use HTML brings the formatting back"); await Writing.MenuAsync(options, "Format/" + format); await World.SettleAsync(100);
            }
            await Deliver(v, subject); got = w.Received(Mail.Dana, subject).Single().Mime;
            suite.Check(got.TextBody != null && got.HtmlBody == null == plain, $"{format}: that is what arrives");
        }
        // An older draft that was set to Rich Text goes out as the HTML it always was, and says so.
        last = main.Compose; await w.Desk.ComposeAsync(main, ComposeMode.New, null, Mail.Sam, adjust: d => Task.FromResult(d with { Format = BodyFormat.RichText })); v = await main.ComposerAsync(last);
        await v.Editor.TypeAsync("x"); await v.SaveAsync(); suite.Equal(BodyFormat.Html, v.Draft!.Format, "an older Rich Text draft becomes HTML");
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}
