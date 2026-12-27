using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Quick, repeated and overlapping actions: the right pane never shows or marks an email that the list has moved on from.</summary>
sealed class BrowsingChallenge : IChecks
{
    public string Area => "Browsing under pressure";
    public int Minimum => 21;
    public int Order => 12;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "pressure", prefs: p => { p.Theme = "Light"; p.FoldersOpen = true; }); var main = w.Main; await w.IndexedAsync();
        async Task Run(MailCommand c, params MessageItem[] rows) { await Commands.RunAsync(main, c, rows.Select(r => r.Row).ToList()); await World.SettleAsync(350); }
        async Task Go(Place next) { await main.NavigateAsync(next); await World.SettleAsync(150); }
        Task Latest() => Go(new Place(ListScope.Latest));
        static bool Plain(MessageItem r) => !r.Header.Outgoing && !r.Header.Draft && (r.Row.Copies?.Count ?? 0) == 0 && r.Key.Account == Mail.Sam;
        MessageItem At(MessageKey key) => main.Row(h => h.Key == key, "the email");

        // ---- Typing right after a search was emptied ----
        var lost = new List<string>();
        foreach (int pause in new[] { 0, 5, 15, 30, 60 })
        {
            await main.SubjectAsync("route 03", Mail.Route); main.Query.Text = "page"; await World.UntilAsync(() => main.Place.Scope.Query == "page", "the search"); await World.SettleAsync(250);
            main.Query.Text = ""; await Browse.TypeAsync(main.Query, "matrix", () => pause); await World.SettleAsync(700);
            if (main.Query.Text != "matrix" || main.Query.CaretIndex != 6 || main.Place.Scope.Query != "matrix") lost.Add($"{pause} ms: {main.Query.Text}, caret {main.Query.CaretIndex}, searched {main.Place.Scope.Query}");
            await main.LeaveSearchAsync(); await World.SettleAsync(150);
        }
        await main.SubjectAsync("route 03", Mail.Route); main.Query.Text = "page"; await World.UntilAsync(() => main.Place.Scope.Query == "page", "the search"); await World.SettleAsync(250);
        main.Query.Text = ""; await Browse.TypeAsync(main.Query, "page", () => 1); await World.SettleAsync(700); if (main.Query.Text != "page" || main.Place.Scope.Query != "page") lost.Add($"again: {main.Query.Text}, searched {main.Place.Scope.Query}"); await main.LeaveSearchAsync(); await World.SettleAsync(150);
        suite.Equal("", string.Join("; ", lost), "words typed right after emptying the search box all arrive and are searched for");
        suite.Equal(Mail.Route, main.ListTitle, "and clearing that search still returns to where the first one began");
        main.Query.Text = "page"; await World.UntilAsync(() => main.Place.Scope.Query == "page", "the search"); await World.SettleAsync(200);
        World.Click(World.ById<Button>(main, "Tab.Calendar")); await World.SettleAsync(150); World.Click(World.ById<Button>(main, "Search.Clear")); await World.SettleAsync(300);
        suite.Check(main.Place.Scope.Kind == ScopeKind.Subject && main.Query.Text == "" && main.ListTitle == Mail.Route, "clearing a search from the calendar clears it too", $"{main.Place.Scope.Kind} {main.Query.Text}");
        if (main.CalendarShown) World.Click(World.ById<Button>(main, "Tab.Mail"));

        // ---- Marked unread before the email is on screen ----
        await Latest(); w.Desk.Pref.MarkRead = MarkRead.WhenLeaving; var calm = main.Rows.Where(r => Plain(r) && !r.Header.Unread).Take(4).Select(r => r.Key).ToArray(); bool Unread(MessageKey key) => w.Service.Inspect(key.Account).Single(i => i.Key == key).Unread;
        await main.OpenAsync(At(calm[1])); main.List.SelectedItem = At(calm[0]); await Commands.RunAsync(main, MailCommand.MarkUnread, main.Chosen);
        await World.UntilAsync(() => main.Reader.Body.Shown == calm[0], "the email"); await World.SettleAsync(300); await main.OpenAsync(At(calm[1])); await World.SettleAsync(350);
        suite.Check(Unread(calm[0]), "an email marked unread while it is still opening stays unread");

        // ---- Deleting an email that has already left its list ----
        await Go(new Place(new ListScope(ScopeKind.Flagged))); var flagged = main.Rows.First(r => r.Key.Account == Mail.Sam && !r.Header.Outgoing); await main.OpenAsync(flagged); await Run(MailCommand.Complete, flagged);
        suite.Check(main.Rows.All(r => r.Key != flagged.Key) && main.Reader.Row?.Key == flagged.Key, "a completed email leaves Flagged and stays open");
        World.Click(main.CommandButton(MailCommand.Delete)); await World.SettleAsync(500);
        suite.Equal(FolderKind.Deleted, w.Service.Inspect(Mail.Sam).Single(i => i.Key == flagged.Key).Folder.Kind, "it can be deleted from there");
        suite.Check(main.Reader.Row == null && main.Chosen.Count == 0 && !main.CommandButton(MailCommand.Delete).IsEnabled, "and then it is gone from the right pane, so a second Delete can't remove it for good", main.Aim());
        await w.Desk.UndoAsync(); await World.SettleAsync(300);

        // ---- Back after the email was filed ----
        await Latest(); main.List.ScrollTo(3000); await World.SettleAsync(100); double pitch = Metric.MessageRow + 5; int from = (int)(3000 / pitch) + 2; // a row and the gap below it
        var filed = main.Rows.Skip(from).First(r => Plain(r) && !r.Header.Unread); int index = main.Rows.IndexOf(filed); var older = main.Rows[index + 1]; await main.OpenAsync(filed); main.List.ScrollTo(3000); await World.SettleAsync(100); double was = main.List.Offset;
        await main.OpenSubjectAsync(filed.Row); await World.SettleAsync(300); await Run(MailCommand.Archive, At(filed.Key)); await main.TravelAsync(false); await World.SettleAsync(400);
        suite.Check(main.Rows.All(r => r.Key != filed.Key), "an email archived elsewhere is gone when Back returns to its list");
        suite.Equal(Browse.Same(older.Key), main.Aim(), "its neighbour is selected instead of the newest email"); suite.Check(Math.Abs(main.List.Offset - was) <= pitch, "and the list stays where it was", $"{was} then {main.List.Offset}");

        // ---- Back twice in a hurry ----
        await main.SubjectAsync("route 03", Mail.Route); main.List.ScrollTo(900); await World.SettleAsync(80); var deep = main.Rows[14]; await main.OpenAsync(deep); await main.Reader.Body.ScrollToAsync(90); main.List.ScrollTo(900); await World.SettleAsync(100);
        double place = main.List.Offset, line = await main.Reader.OffsetAsync(); var route = main.Place.Scope; await main.SubjectAsync("weekly", "Weekly status"); await World.SettleAsync(200); var hurried = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            var first = main.TravelAsync(false); while (main.Place.Scope != route) await Dispatcher.Yield(DispatcherPriority.Background);
            if (i > 0) await Task.Delay(i * 12); await main.TravelAsync(false); await World.SettleAsync(250); await first;
            await main.TravelAsync(true); await World.UntilAsync(() => main.Reader.Body.Shown == main.Place.Selected, "the email"); await World.SettleAsync(150); double read = await main.Reader.OffsetAsync();
            if (main.Place.Scope != route || Math.Abs(main.List.Offset - place) > 1 || main.Aim() != Browse.Same(deep.Key) || Math.Abs(read - line) > 2) hurried.Add($"{i}: {main.Place.Scope.Kind} {place}->{main.List.Offset} {line}->{read} {main.Aim()}");
            await main.TravelAsync(true); await World.SettleAsync(250);
        }
        suite.Equal("", string.Join("; ", hurried), "going back twice in a hurry still remembers the exact place in between");
        await main.TravelAsync(false); await World.UntilAsync(() => main.Place.Scope == route && main.Reader.Body.Shown == deep.Key, "the email"); await World.SettleAsync(200); await main.Reader.Body.ScrollToAsync(20); await World.SettleAsync(80); double moved = await main.Reader.OffsetAsync();
        World.Click(main.Filter.Part(deep.Header.Outgoing ? 2 : 1)); await World.SettleAsync(400); suite.Check(line > 60 && main.Reader.Row?.Key == deep.Key && Math.Abs(await main.Reader.OffsetAsync() - moved) < 2, "a filter leaves the open email exactly where I have scrolled to", $"{line}, {moved} then {await main.Reader.OffsetAsync()}");
        World.Click(main.Filter.Part(0)); await World.SettleAsync(300);

        // ---- Dropping several on a folder ----
        await Latest(); var three = main.Rows.Where(Plain).Take(3).ToArray(); main.List.SelectMany(three); await World.SettleAsync(150); var admin = w.Desk.Work.Mailbox.Folders.First(f => f.Account == Mail.Sam && f.Name == "Admin"); int held = w.Service.Inspect(Mail.Sam).Count(i => i.Folder.Id == admin.Id);
        var target = World.All<Button>(main).First(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Go.Folder" && World.All<TextBlock>(b).Any(t => t.Text == admin.Name));
        var drop = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, [new DataObject(typeof(MessageRow[]), main.Carried(three[1])), DragDropKeyStates.None, DragDropEffects.Move, target, new Point(4, 4)], null)!; drop.RoutedEvent = DragDrop.DropEvent;
        target.RaiseEvent(drop); await World.SettleAsync(600); suite.Equal(held + 3, w.Service.Inspect(Mail.Sam).Count(i => i.Folder.Id == admin.Id), "dropping several emails on a folder in the sidebar moves every one");
        await w.Desk.UndoAsync(); await World.SettleAsync(400); suite.Equal(held, w.Service.Inspect(Mail.Sam).Count(i => i.Folder.Id == admin.Id), "and one Undo brings them all back");

        // ---- A notice about an email that was deleted since ----
        await main.SubjectAsync("route 03", Mail.Route); var binned = main.Rows.Last(r => Plain(r)); await Run(MailCommand.Delete, binned); await Latest(); main.Bring(binned.Key); await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Subject, "the subject"); await World.SettleAsync(400);
        suite.Equal(binned.Key, main.Reader.Row?.Key, "a notice or reminder opens exactly its email, even from Deleted Items");

        // ---- Two of my own accounts, and the shared copy arriving first ----
        const string twice = "One email for both of my accounts"; await w.DeliverAsync(Mail.Dana, $"{Mail.Freelance},{Mail.Sam}", twice, "<p>Twice</p>"); await Go(new Place(new ListScope(ScopeKind.Unread))); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == twice), "the email", 20);
        MessageItem Twice() => main.Row(h => h.Subject == twice, twice); suite.Equal(1, main.Rows.Count(r => r.Header.Subject == twice), "an email in both of my accounts is one row in Unread"); var mine = Twice().Key;
        await main.OpenAsync(Twice()); await Run(MailCommand.MarkRead, Twice()); suite.Equal(mine, Twice().Key, "read, it keeps its place there for now"); suite.Equal(1, main.Rows.Count(r => r.Header.Subject == twice), "still as one row");
        await Latest(); await Go(new Place(new ListScope(ScopeKind.Unread))); suite.Check(main.Rows.All(r => r.Header.Subject != twice), "and is gone on the next visit, though the other account holds an unread copy");
        const string both = "The shared copy came first"; await Latest(); await w.DeliverAsync(Mail.Dana, Mail.Reports, both, "<p>Early</p>"); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == both), "the shared copy", 20);
        var shared = main.Row(h => h.Subject == both, both); await main.OpenAsync(shared); await LateCopyAsync(w, shared.Header, Mail.Sam); await World.UntilAsync(() => main.Reader.Row?.Key.Account == Mail.Sam && main.Reader.Body.Shown == main.Reader.Row.Key, "my copy", 20); await World.SettleAsync(500);
        suite.Equal("Inbox:unread", w.CopiesIn(Mail.Reports, both), "my own copy taking over from a shared one doesn't mark the shared one read");

        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    /// <summary>The same email reaches one more mailbox a little later.</summary>
    static async Task LateCopyAsync(World w, MessageHeader h, string to)
    {
        await using var sender = w.Service.Connect(Mail.Dana); var person = new MailAddress("", to);
        var message = new OutgoingMessage { From = h.From, To = [person], Subject = h.Subject, Html = "<p>Early</p>", InternetMessageId = h.InternetMessageId, Date = h.Sent };
        var result = await sender.SubmitAsync(new(Mail.Dana, h.InternetMessageId + "-late", h.From, message.To, [], [], w.Desk.Work.Formats.Encode(message), h.InternetMessageId + "-late"), CancellationToken.None);
        if (result.Outcome != SubmitOutcome.Accepted) throw new InvalidOperationException("The practice service refused a check message: " + result.Message);
        await w.Desk.Work.Mailbox.SyncAsync(CancellationToken.None);
    }
}

/// <summary>A draft in the right pane stays until the user chooses something else, and what follows it belongs to the list beside it.</summary>
sealed class WritingBesideTheList : IChecks
{
    public string Area => "Browsing while writing";
    public int Minimum => 13;
    public int Order => 12;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "beside", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync();
        async Task Run(MailCommand c, params MessageItem[] rows) { await Commands.RunAsync(main, c, rows.Select(r => r.Row).ToList()); await World.SettleAsync(350); }
        async Task Go(Place next) { await main.NavigateAsync(next); await World.SettleAsync(150); }
        Task Latest() => Go(new Place(ListScope.Latest));
        static bool Plain(MessageItem r) => !r.Header.Outgoing && !r.Header.Draft && (r.Row.Copies?.Count ?? 0) == 0 && r.Key.Account == Mail.Sam;

        // ---- Writing goes on whatever the list does ----
        await main.SubjectAsync("route 03", Mail.Route); var route = main.Place.Scope; var asked = main.Row(h => h.From.Address == Mail.Marcus, "a message from Marcus"); await main.OpenAsync(asked);
        World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var view = await main.ComposerAsync(); await view.Editor.TypeAsync("Half a sentence"); var draft = view.Id;
        bool Writing() => main.Compose == view && view.IsVisible && !main.Reader.IsVisible;
        main.Query.Text = "quayside"; await World.UntilAsync(() => main.Place.Scope.Query == "quayside", "the search"); await World.SettleAsync(250); World.Key(main.Query, Key.Enter); await World.SettleAsync(400);
        suite.Check(main.Rows.Count > 0 && Writing(), "Enter in the search box runs the search and leaves my reply on screen"); await main.LeaveSearchAsync(); await World.SettleAsync(250);
        World.Click(main.Filter.Part(2)); await World.SettleAsync(400); suite.Check(main.Place.Filter == BoxFilter.Sent && Writing(), "so does the filter above the list"); World.Click(main.Filter.Part(0)); await World.SettleAsync(400);
        suite.Check(Writing(), "in both directions");
        main.List.SelectedItem = main.Rows.First(r => r.Key.IsLocalDraft && r.Key.DraftId == draft); await World.SettleAsync(200); suite.Check(Writing(), "selecting the draft's own row keeps it open");
        World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(400); suite.Equal(main.Reader.Row?.Key, (main.List.SelectedItem as MessageItem)?.Key, "the Mail tab highlights the email it returns to"); suite.Check(main.Reader.Row != null && main.Aim() == Browse.Same(main.Reader.Row.Key), "which is also the toolbar's", main.Aim());
        main.List.SelectedItem = main.Rows.First(r => r.Key.IsLocalDraft && r.Key.DraftId == draft); await World.UntilAsync(() => main.Compose?.Id == draft, "the draft"); await main.SubjectAsync("weekly", "Weekly status"); await main.TravelAsync(false); await World.SettleAsync(200);
        World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(400);
        suite.Check(main.Place.Scope == route && main.Reader.Row is { } here && main.Rows.Any(r => r.Key == here.Key) && main.Aim() == Browse.Same(here.Key), "after Back to a draft, the Mail tab opens an email of this subject and not of the one just left", main.Reader.Row?.SubjectName);
        // A draft in its own window can't open here as well.
        w.Desk.ComposeWindow(draft); var own = w.Desk.Windows.OfType<DraftWindow>().Single(); await World.UntilAsync(() => own.Compose.Ready, "the draft's window"); await main.CloseDraftAsync(main.Drafts.First(d => d.Id == draft)); await World.SettleAsync(200);
        main.List.SelectedItem = main.Rows.First(r => r.Key.IsLocalDraft && r.Key.DraftId == draft); await World.SettleAsync(200); await main.SubjectAsync("weekly", "Weekly status"); await main.TravelAsync(false); await World.SettleAsync(300);
        suite.Check(main.Compose == null && main.Reader.Row == null && main.Chosen.All(r => r.Key.IsLocalDraft), "Back to a draft that is open in its own window leaves no other email beside it", main.Aim());
        // An email that was about to open when the draft came up doesn't push it away.
        await own.CloseAsync(); await Latest(); main.List.SelectedItem = main.Rows[2]; main.List.SelectedItem = main.Rows[3]; main.ShowDraft(draft, false); await World.SettleAsync(500); suite.Check(main.Compose?.Id == draft && !main.Reader.IsVisible, "a draft opened while an arrow key moves through the list stays open");
        World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(300); suite.Equal(Browse.Same(main.Rows[3].Key), main.Aim(), "and the Mail tab shows the email the key stopped at");
        await w.Desk.DiscardAsync(draft); await World.SettleAsync(400);

        // ---- A search after the email being answered was deleted ----
        await Latest(); var gone = main.Rows.First(r => Plain(r) && !r.Header.Unread); await main.OpenAsync(gone); var next = main.Rows[main.Rows.IndexOf(gone) + 1]; World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); view = await main.ComposerAsync(); draft = view.Id;
        await Run(MailCommand.Delete, gone); main.Query.Text = "quayside"; await World.UntilAsync(() => main.Place.Scope.Query == "quayside", "the search"); await World.SettleAsync(250);
        World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(400); suite.Check(main.Reader.Row?.Key == next.Key && main.Chosen.Single().Key == next.Key, "leaving the reply during a search shows the next email and not the deleted one", main.Aim());
        await main.LeaveSearchAsync(); await World.SettleAsync(250); await w.Desk.DiscardAsync(draft); await World.SettleAsync(300);

        // ---- Several selected, then a subject that holds nothing but a draft ----
        const string only = "Only a draft is left"; await w.DeliverAsync(Mail.Dana, Mail.Sam, only, "<p>Question</p>"); await Latest(); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == only), "the email", 20); var question = main.Row(h => h.Subject == only, only);
        var subject = ListScope.Subject(question.Row.SubjectId); await main.OpenAsync(question); World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); view = await main.ComposerAsync(); await view.Editor.TypeAsync("Answer"); await view.SaveAsync(); World.Click(World.ById<Button>(main, "Tab.Mail")); await Run(MailCommand.Delete, question);
        main.List.SelectMany(main.Rows.Take(3).ToList()); await World.SettleAsync(500); bool several = main.Shows("messages selected"); await main.NavigateAsync(new Place(subject));
        suite.Check(several && main.Rows.Count == 1 && main.Rows[0].Key.IsLocalDraft && !main.Shows("messages selected"), "a list with only a draft drops the summary of the selection before it", $"{main.Rows.Count} rows");
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

}
