using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Controlled;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Which email a key, a button and Undo mean. Told as the owner lives it: the mailbox takes a moment to answer, a tab lies in front of the list, a key is held too long.</summary>
sealed class RightEmailChecks : IChecks
{
    public string Area => "The right email";
    public int Minimum => 25;

    public async Task RunAsync(Suite s)
    {
        await using var w = await World.OpenAsync(s, "right-email", prefs: p => (p.Theme, p.MarkRead) = ("Light", MarkRead.Never)); var main = w.Main; await w.IndexedAsync(); var work = w.Desk.Work; var faults = w.Service.Faults;
        FolderKind? Where(MessageItem m) => work.Mailbox.Folders.FirstOrDefault(f => f.Id == Now(m)?.FolderId && f.Account == m.Key.Account)?.Kind;
        // A moved email has a new key, so it is looked up by the id its sender gave it.
        MessageHeader? Now(MessageItem m) => w.Service.Inspect(m.Key.Account).Where(i => MimeKit.MimeMessage.Load(new MemoryStream(i.Mime)).MessageId == m.Header.InternetMessageId.Trim('<', '>')).Select(i => m.Header with { FolderId = i.Folder.Id, Unread = i.Unread }).FirstOrDefault();
        bool Shown(MessageItem m) => main.Rows.Any(r => r.Header.InternetMessageId == m.Header.InternetMessageId);
        MessageItem[] Plain() => [.. main.Rows.Where(r => !r.Header.Outgoing && !r.Header.Draft && (r.Row.Copies?.Count ?? 0) == 0 && r.Header.InternetMessageId.Length > 0)];
        async Task ChooseAsync(MessageItem m) { main.List.UnselectAll(); main.List.SelectedItem = m; await World.UntilAsync(() => main.Reader.Body.Shown == m.Key, "the email"); main.List.FocusRow(m); await World.SettleAsync(120); }
        static async Task<bool> Within(double seconds, Func<bool> so) { try { await World.UntilAsync(so, "it", seconds); return true; } catch (TimeoutException) { return false; } }
        bool Press(Key k, ModifierKeys mods = 0, bool again = false) => main.Press(k, mods, MainWindow.PressFrom.List, again);
        await main.NavigateAsync(new Place(ListScope.Latest, BoxFilter.Inbox)); await World.UntilAsync(() => Plain().Length > 12, "the inbox"); await World.SettleAsync(300);

        // I delete one email, then another, see that it was the wrong one and press Ctrl+Z at once. The mailbox hasn't answered yet.
        var first = Plain()[2]; await ChooseAsync(first); Press(Key.Delete); await World.UntilAsync(() => w.Desk.UndoTitle != null && !Shown(first), "the first delete"); await World.SettleAsync(300);
        var second = Plain()[2]; await ChooseAsync(second); faults.Latency = TimeSpan.FromSeconds(1.6); Press(Key.Delete); await World.UntilAsync(() => !Shown(second), "it to leave the list");
        Press(Key.Z, ModifierKeys.Control); await World.SettleAsync(700); s.Check(main.StatusText.Contains("as soon as the mailbox has answered", StringComparison.Ordinal), "Undo before the mailbox has answered says that it waits", main.StatusText);
        s.Check(await Within(12, () => Shown(second) && main.StatusText.StartsWith("Undone", StringComparison.Ordinal)), "Ctrl+Z straight after a delete brings back that email", main.StatusText); faults.Latency = TimeSpan.Zero;
        s.Check(main.StatusText.Contains(SubjectText.Display(second.Header.Subject), StringComparison.Ordinal), "and names it", main.StatusText); s.Equal<FolderKind?>(FolderKind.Deleted, Where(first), "the one deleted before it stays deleted");
        Press(Key.Z, ModifierKeys.Control); s.Check(await Within(8, () => Shown(first)), "a second Ctrl+Z brings back the one before"); await World.SettleAsync(300);

        // I bring one back and close Correspo in the same breath. It waits for that as it waits for the delete.
        await ChooseAsync(first); Press(Key.Delete); await World.UntilAsync(() => !Shown(first), "the delete"); await World.SettleAsync(300); faults.Latency = TimeSpan.FromSeconds(1.2); Press(Key.Z, ModifierKeys.Control); await World.SettleAsync(200); var waits = w.Desk.Unanswered; bool early = waits.IsCompleted;
        await Within(10, () => waits.IsCompleted); s.Check(!early && waits.IsCompletedSuccessfully && Where(first) == FolderKind.Inbox, "Correspo doesn't close over an email that is just being brought back", $"done at once {early}, then {waits.Status}, in {Where(first)}"); faults.Latency = TimeSpan.Zero; await Within(8, () => Shown(first)); await World.SettleAsync(300);

        // The mailbox refuses, and I pressed Ctrl+Z meanwhile. Nothing older may be touched.
        await ChooseAsync(first); Press(Key.Delete); await World.UntilAsync(() => !Shown(first), "the delete"); await World.SettleAsync(300); var third = Plain()[3]; await ChooseAsync(third);
        faults.FailChange(third.Key.Id, MailError.Conflict); faults.Latency = TimeSpan.FromSeconds(1.2); Press(Key.Delete); await World.SettleAsync(250); Press(Key.Z, ModifierKeys.Control); await World.SettleAsync(3200); faults.Clear(); await World.SettleAsync(300);
        s.Check(Where(first) == FolderKind.Deleted && Where(third) == FolderKind.Inbox, "Ctrl+Z during a delete that is then refused doesn't reach for an older one", $"{Where(first)}, {Where(third)}");
        s.Check(main.StatusText.Contains("did not change", StringComparison.Ordinal), "and the refusal stays on the screen", main.StatusText); await w.Desk.UndoAsync(); await World.UntilAsync(() => Shown(first), "the way back"); await World.SettleAsync(300);

        // One press, one email.
        var held = Plain()[1]; await ChooseAsync(held); int before = main.Rows.Count; Press(Key.Delete); for (int i = 0; i < 25; i++) { await Task.Delay(40); Press(Key.Delete, again: true); } await World.SettleAsync(500);
        s.Check(!Shown(held) && main.Rows.Count == before - 1, "Delete held for a second deletes one email", $"{before - main.Rows.Count}"); await w.Desk.UndoAsync(); await World.UntilAsync(() => Shown(held), "it back"); await World.SettleAsync(300);
        s.Check(main.Once(MailCommand.Delete, true) && !main.Once(MailCommand.Delete, true), "the second click of a double-click on Delete is no second delete"); await Task.Delay(700); s.Check(main.Once(MailCommand.Delete, true), "a click after that counts again");

        // Another email lies in front, in a tab. The list still has the keyboard.
        var chosen = Plain()[1]; var other = Plain()[4]; await ChooseAsync(chosen); await main.OpenTabAsync(other.Row); await World.UntilAsync(() => main.TabReader?.Body.Shown == other.Key, "the tab"); main.List.FocusRow(chosen); await World.SettleAsync(200);
        s.Check(main.List.IsKeyboardFocusWithin && main.Aside?.Row.Key == other.Key, "a tab is in front and the list has the keyboard"); Press(Key.Insert); await World.SettleAsync(400);
        s.Check(main.Rows.First(r => r.Key == other.Key).Header.Flag.State == FlagState.Flagged && main.Rows.First(r => r.Key == chosen.Key).Header.Flag == chosen.Header.Flag, "Insert flags the email that is in front"); await w.Desk.UndoAsync(); await World.SettleAsync(300);
        Press(Key.Delete); s.Check(await World.SoonAsync(() => !Shown(other) && main.Mails.Count == 0) && Shown(chosen), "Delete deletes the email in front and closes its tab. The one highlighted in the list stays"); await w.Desk.UndoAsync(); await World.UntilAsync(() => Shown(other), "it back"); await World.SettleAsync(300);

        // The Delete button of the toolbar, then Ctrl+Z on the keyboard, wherever the keyboard went.
        var clicked = Plain()[2]; await ChooseAsync(clicked); var button = main.CommandButton(MailCommand.Delete); button.Focus(); World.Click(button); await World.UntilAsync(() => !Shown(clicked), "the delete"); await World.SettleAsync(300); button.Focus();
        s.Check(Press(Key.Z, ModifierKeys.Control) && await World.SoonAsync(() => Shown(clicked)), "after a click on Delete, Ctrl+Z works although the button has the keyboard"); await World.SettleAsync(300);

        // Of three, one is refused. What was done and what wasn't is said in one sentence.
        var three = Plain().Where(r => r.Header.Flag.State == FlagState.None).Skip(3).Take(3).ToArray(); main.List.SelectMany(three); await World.SettleAsync(200); faults.FailChange(three[1].Key.Id, MailError.Conflict); await Commands.RunAsync(main, MailCommand.ToggleFlag, [.. three.Select(t => t.Row)]); await World.SettleAsync(250);
        s.Check(main.StatusText.Contains("1 of 3 messages did not change", StringComparison.Ordinal) && main.StatusText.Contains("Flagged", StringComparison.Ordinal), "one of three refused: both halves are said together", main.StatusText); await World.ShotAsync(main, Path.Combine(s.Evidence, "partly.png")); faults.Clear(); await w.Desk.UndoAsync(); await World.SettleAsync(300);

        // On a train.
        var train = Plain().First(r => r.Header.Unread && r.Key != chosen.Key); await ChooseAsync(chosen); faults.Offline = true; await World.SettleAsync(200); Press(Key.Delete); await World.SettleAsync(500);
        s.Check(Shown(chosen) && main.StatusText.Contains("Try it again", StringComparison.Ordinal) && !main.StatusText.Contains("will try", StringComparison.Ordinal), "without a connection a delete doesn't promise what won't happen", main.StatusText);
        w.Desk.Say("Quiet"); await w.Desk.SetUnreadAsync([train.Row], false, true); await World.SettleAsync(300); s.Equal("Quiet", main.StatusText, "an email read without a connection brings no error"); faults.Offline = false;
        s.Check(await Within(10, () => Now(train)?.Unread == false), "and it counts as read in the mailbox as soon as there is a connection");

        // Brought back on the phone a moment ago, it isn't deleted for good because it used to lie in Deleted Items.
        var back = Plain()[3]; await w.Desk.DeleteAsync(main, [back.Row], false); await World.UntilAsync(() => !Shown(back), "the delete"); var bin = work.Folder(back.Key.Account, FolderKind.Deleted)!; await main.NavigateAsync(new Place(ListScope.Folder(bin.Account, bin.Id))); await World.UntilAsync(() => Shown(back), "it in Deleted Items");
        var lying = main.Rows.First(r => r.Header.InternetMessageId == back.Header.InternetMessageId); Dialog.Answer = (_, _) => { work.Mailbox.ApplyAsync(new MailChange.Move([lying.Key], work.Folder(back.Key.Account, FolderKind.Inbox)!.Id), default).GetAwaiter().GetResult(); return 0; };
        try { await w.Desk.DeleteAsync(main, [lying.Row], false); } finally { Dialog.Answer = null; }
        await World.SettleAsync(300); s.Check(Now(back) != null && Where(back) == FolderKind.Inbox, "an email that was brought back meanwhile isn't deleted for good", main.StatusText); await main.NavigateAsync(new Place(ListScope.Latest, BoxFilter.Inbox)); await World.UntilAsync(() => Shown(back), "the inbox"); await World.SettleAsync(300);

        // In a window of its own, a refusal is said there.
        var alone = Plain()[2]; var own = MessageWindow.Open(w.Desk, alone.Row); await World.UntilAsync(() => own.Reader.Body.Shown == alone.Key, "its window"); faults.FailChange(alone.Key.Id, MailError.Conflict); own.Press(Key.Delete, 0); await World.SettleAsync(600);
        s.Check(own.IsVisible && World.All<TextBlock>(own).Any(t => t.IsVisible && t.Text.Contains("did not change", StringComparison.Ordinal)), "in an email's own window a refusal is said in that window"); await World.ShotAsync(own, Path.Combine(s.Evidence, "own-window.png")); faults.Clear(); own.Close();

        // Reply pressed twice while the text is still being fetched.
        var slow = Plain()[4]; faults.Latency = TimeSpan.FromSeconds(1); var one = w.Desk.ComposeAsync(main, ComposeMode.Forward, slow.Row); var two = w.Desk.ComposeAsync(main, ComposeMode.Forward, slow.Row); await Task.WhenAll(one, two); faults.Latency = TimeSpan.Zero;
        await World.UntilAsync(() => main.Drafts.Count > 0, "the draft"); await World.SettleAsync(300); s.Equal(1, main.Drafts.Count, "Forward pressed twice is one draft"); await main.CloseDraftAsync(main.Drafts[0]);

        await DraftsAsync(s, w);
        s.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    /// <summary>"does ctrl+z undo a draft delete? if not, please make it so..."</summary>
    static async Task DraftsAsync(Suite s, World w)
    {
        var main = w.Main; var work = w.Desk.Work;
        async Task<Guid> WriteAsync(string subject) { var v = await main.WriteAsync(subject); await v.SaveAsync(); var id = v.Id; await main.CloseDraftAsync(main.Drafts.Single(d => d.Id == id)); return id; }
        await WriteAsync("The next draft"); await Task.Delay(30); var gone = await WriteAsync("Thrown away"); await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Thrown away"), "the drafts");
        bool There() => main.Rows.Any(r => r.Header.Subject == "Thrown away");
        async Task<ComposeView> ThrowAsync() { main.List.UnselectAll(); main.List.SelectedItem = main.Rows.First(r => r.Header.Subject == "Thrown away"); await World.UntilAsync(() => main.Compose is { Ready: true } c && c.SubjectBox.Text == "Thrown away", "the draft"); World.Click(World.ById<Button>(main.Compose!, "Compose.Discard")); await World.UntilAsync(() => !There() && main.Compose is { Ready: true } n && n.SubjectBox.Text != "Thrown away", "the next draft to open"); await World.SettleAsync(300); return main.Compose!; }

        var next = await ThrowAsync(); s.Check(main.Press(Key.Z, ModifierKeys.Control, MainWindow.PressFrom.List) && await World.SoonAsync(There), "Ctrl+Z after a draft was thrown away brings it back"); await World.SettleAsync(400);
        next = await ThrowAsync(); await next.FocusAsync(true); await World.SettleAsync(200); s.Check(main.Press(Key.Z, ModifierKeys.Control, MainWindow.PressFrom.Editor) && await World.SoonAsync(There), "also when the next draft is open and has the keyboard"); await World.SettleAsync(400);
        next = await ThrowAsync(); await next.FocusAsync(true); await next.Editor.TypeAsync("New words"); await World.UntilAsync(() => next.Editor.State.CanUndo, "the words"); s.Check(!main.Press(Key.Z, ModifierKeys.Control, MainWindow.PressFrom.Editor), "once something is written there, the key belongs to that text"); await World.SettleAsync(200); s.Check(!There(), "and the draft stays away until it is asked for");
        World.Click(main.CommandButton(MailCommand.Undo)); s.Check(await World.SoonAsync(There), "the Undo button still brings it back"); await World.SettleAsync(300);
    }
}
