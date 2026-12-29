using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Correspo.Shell;

namespace Correspo.Verify;

static class Browse
{
    /// <summary>Presses the left button on a row the way WPF delivers it: the tunnelling event first, then the bubbling one unless it was handled.</summary>
    public static void Press(this MainWindow main, MessageItem item, bool down)
    {
        main.List.ScrollIntoView(item); main.List.UpdateLayout();
        var row = (ListBoxItem)main.List.ItemContainerGenerator.ContainerFromItem(item); bool handled = false;
        foreach (var e in down ? new[] { Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent } : [Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent])
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = e };
            if (!handled) row.RaiseEvent(args); handled = args.Handled;
        }
        if (!down) Mouse.Capture(null);
    }
    public static void Click(this MainWindow main, MessageItem item) { main.Press(item, true); main.Press(item, false); }
    /// <summary>Types at the caret, one letter at a time.</summary>
    public static async Task TypeAsync(TextBox box, string text, Func<int> gap)
    {
        foreach (var c in text) { int at = box.CaretIndex; box.Text = box.Text.Insert(at, c.ToString()); box.CaretIndex = at + 1; await Task.Delay(gap()); }
    }
    /// <summary>Every copy of one email in a mailbox, as the service holds it.</summary>
    public static string CopiesIn(this World w, string account, string subject) =>
        string.Join(' ', w.Service.Inspect(account).Where(i => Mail.Parse(i.Mime).Subject == subject).Select(i => $"{i.Folder.Kind}:{(i.Unread ? "unread" : "read")}").Order());
    public static bool Shows(this DependencyObject root, string text) => World.All<TextBlock>(root).Any(t => t.IsVisible && t.Text.Contains(text, StringComparison.Ordinal));
    /// <summary>The highlighted row, the email on screen and the target of the toolbar. They must be one and the same.</summary>
    public static string Aim(this MainWindow main) => $"{(main.List.SelectedItem as MessageItem)?.Key} {main.Reader.Row?.Key} {string.Join(',', main.Chosen.Select(r => r.Key))}";
    public static string Same(MessageKey key) => $"{key} {key} {key}";
}

/// <summary>The toolbar, the highlighted row and the open email are always the same email, and nothing acts on mail the user didn't choose.</summary>
sealed class BrowsingSafety : IChecks
{
    public string Area => "Browsing safety";
    public int Minimum => 46;
    public int Order => 12;

    public async Task RunAsync(Suite suite)
    {
        // The default for marking as read stays on, because that is what most people use.
        await using var w = await World.OpenAsync(suite, "browsing", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync();
        async Task Run(MailCommand c, params MessageItem[] rows) { await Commands.RunAsync(main, c, rows.Select(r => r.Row).ToList()); await World.SettleAsync(350); }
        async Task Latest() { await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(100); }

        // ---- One email in my mailbox and in a shared one ----
        const string both = "One email for two mailboxes";
        await w.DeliverAsync(Mail.Dana, $"{Mail.Reports},{Mail.Sam}", both, "<p>For Sam and the team</p>"); await Latest();
        await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == both), "the email", 20);
        MessageItem Both() => main.Row(h => h.Subject == both, both);
        suite.Equal($"1 {Mail.Sam} {Mail.Reports}", $"{main.Rows.Count(r => r.Header.Subject == both)} {Both().Key.Account} {string.Join(',', Both().Row.Copies!.Select(k => k.Account))}", "an email that also reached a shared mailbox is one row, and it is my copy");
        await main.OpenAsync(Both()); await Run(MailCommand.MarkRead, Both());
        suite.Equal("Inbox:read", w.CopiesIn(Mail.Sam, both), "marking it read changes mine"); suite.Equal("Inbox:unread", w.CopiesIn(Mail.Reports, both), "and leaves the shared copy unread for colleagues");
        await Run(MailCommand.Archive, Both());
        suite.Equal("Archive:read", w.CopiesIn(Mail.Sam, both), "archiving moves mine"); suite.Equal("Inbox:unread", w.CopiesIn(Mail.Reports, both), "and leaves the shared copy in its Inbox");
        suite.Check(main.StatusText.Contains("A copy stays in ", StringComparison.Ordinal), "the notice says that a copy stays in the other mailbox", main.StatusText);
        suite.Check(main.Rows.All(r => r.Header.Subject != both), "and the email leaves Latest mail");
        await w.Desk.UndoAsync(); await World.SettleAsync(400); suite.Equal("Inbox:read / Inbox:unread", w.CopiesIn(Mail.Sam, both) + " / " + w.CopiesIn(Mail.Reports, both), "Undo restores mine only");
        await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == both), "the row again"); await main.OpenAsync(Both()); var below = main.Rows[main.Rows.IndexOf(Both()) + 1];
        await Run(MailCommand.Delete, Both()); await World.UntilAsync(() => main.Reader.Body.Shown == below.Key, "the next email");
        suite.Equal("Deleted:read / Inbox:unread", w.CopiesIn(Mail.Sam, both) + " / " + w.CopiesIn(Mail.Reports, both), "deleting removes mine only");
        suite.Equal(Browse.Same(below.Key), main.Aim(), "and opens the next email, not the copy of the one just deleted");
        await w.Desk.UndoAsync(); await World.SettleAsync(400); suite.Equal("Inbox:read / Inbox:unread", w.CopiesIn(Mail.Sam, both) + " / " + w.CopiesIn(Mail.Reports, both), "Undo restores mine only, after a delete too");

        const string self = "A note to myself"; await w.DeliverAsync(Mail.Sam, Mail.Sam, self, "<p>Remember</p>"); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == self), "the note", 20);
        suite.Equal("Inbox Sent", string.Join(' ', w.CopiesIn(Mail.Sam, self).Split(' ').Select(s => s.Split(':')[0])), "a note to myself is held twice in one mailbox");
        await Run(MailCommand.Delete, main.Row(h => h.Subject == self, self));
        suite.Equal("Deleted Deleted", string.Join(' ', w.CopiesIn(Mail.Sam, self).Split(' ').Select(s => s.Split(':')[0])), "both copies in one mailbox still go together"); suite.Check(main.StatusText.Contains("including the matching copy", StringComparison.Ordinal), "and the notice says so", main.StatusText);

        // ---- Marked unread means "later" ----
        var single = main.Rows.Where(r => !r.Header.Unread && !r.Header.Outgoing && !r.Header.Draft && (r.Row.Copies?.Count ?? 0) == 0 && r.Key.Account == Mail.Sam).Take(2).ToArray(); var (later, other) = (single[0].Key, single[1].Key);
        MessageItem At(MessageKey key) => main.Row(h => h.Key == key, "the email"); bool Unread() => w.Service.Inspect(later.Account).Single(i => i.Key == later).Unread;
        async Task Leave() { await main.OpenAsync(At(other)); await World.SettleAsync(350); }
        await main.OpenAsync(At(later)); await Run(MailCommand.MarkUnread, At(later)); suite.Check(Unread(), "an open email can be marked unread");
        await Leave(); suite.Check(Unread(), "moving on doesn't undo that");
        await main.OpenAsync(At(later)); await Leave(); suite.Check(!Unread(), "opening it again and moving on counts as reading");
        await main.OpenAsync(At(later)); await Run(MailCommand.MarkUnread, At(later)); await Run(MailCommand.MarkRead, At(later)); await w.Desk.UndoAsync(); await World.SettleAsync(300);
        await Leave(); suite.Check(Unread(), "undoing Mark read holds in the same way");
        w.Desk.Pref.MarkRead = MarkRead.AfterDelay; w.Desk.Pref.MarkReadSeconds = 1;
        await main.OpenAsync(At(later)); await World.UntilAsync(() => !Unread(), "the delay to pass"); await World.SettleAsync(300); suite.Check(!At(later).Header.Unread, "after a delay an open email counts as read");
        await Run(MailCommand.MarkUnread, At(later)); await World.SettleAsync(1500); suite.Check(Unread(), "but the delay doesn't start again for one just marked unread");
        await Leave(); w.Desk.Pref.MarkRead = MarkRead.WhenLeaving;

        // ---- Searching while writing ----
        await main.SubjectAsync("route 03", Mail.Route); var asked = main.Row(h => h.From.Address == Mail.Marcus, "a message from Marcus"); await main.OpenAsync(asked);
        World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var view = await main.ComposerAsync(); await view.Editor.TypeAsync("Half a sentence"); var draft = view.Id;
        async Task<bool> Writing() => main.Compose == view && view.IsVisible && !main.Reader.IsVisible && (await view.Editor.HtmlAsync()).Contains("Half a sentence", StringComparison.Ordinal);
        async Task Search(string text) { main.Query.Text = text; await World.UntilAsync(() => main.Place.Scope.Query == text, "the search " + text); await World.SettleAsync(250); }
        await Search("route 03"); suite.Check(await Writing() && main.Rows.Any(r => r.Key == asked.Key), "a search that finds the open email leaves my reply on screen");
        suite.Equal(asked.Key, (main.List.SelectedItem as MessageItem)?.Key, "the email is highlighted in the results");
        await Search("route 03 from:marcus"); suite.Check(await Writing(), "refining the search does too"); await Search("quayside"); suite.Check(await Writing(), "and one that doesn't find it");
        await main.LeaveSearchAsync(); await World.SettleAsync(250); suite.Check(await Writing() && main.ListTitle == Mail.Route, "clearing the search returns to the list and still leaves my reply alone");

        // ---- Back to a draft ----
        World.Click(World.ById<Button>(main, "Tab.Mail")); await World.UntilAsync(() => main.Rows.Any(r => r.Key.IsLocalDraft && r.Key.DraftId == draft), "the draft in its subject"); await World.SettleAsync(200);
        suite.Equal(Browse.Same(asked.Key), main.Aim(), "the Mail tab returns to the highlighted email");
        MessageItem Draft() => main.Rows.First(r => r.Key.IsLocalDraft && r.Key.DraftId == draft);
        main.Click(Draft()); await World.UntilAsync(() => main.Compose?.Id == draft, "the draft"); await main.SubjectAsync("weekly", "Weekly status"); var weekly = main.Reader.Row!.Key;
        await main.TravelAsync(false); await World.SettleAsync(200); suite.Check(main.Compose?.Id == draft && !main.Reader.IsVisible && main.List.SelectedItem == Draft(), "Back returns to the draft that was selected");
        await main.TravelAsync(true); await World.SettleAsync(200); suite.Check(main.Compose == null && main.Aim() == Browse.Same(weekly), "and Forward to the email after it", main.Aim());
        await w.Desk.DiscardAsync(draft); await World.SettleAsync(400);

        // ---- Deleting the email being answered ----
        for (int way = 0; way < 2; way++)
        {
            await Latest(); var gone = main.Rows.First(r => !r.Header.Outgoing && !r.Header.Draft && (r.Row.Copies?.Count ?? 0) == 0 && r.Header.Subject != both); await main.OpenAsync(gone); var next = main.Rows[main.Rows.IndexOf(gone) + 1];
            World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); await main.ComposerAsync(); await Run(MailCommand.Delete, gone); await World.UntilAsync(() => main.Rows.All(r => r.Key != gone.Key), "the delete");
            suite.Check(main.Compose != null, way == 0 ? "deleting an email leaves the reply to it open" : "and again");
            if (way == 0) World.Click(World.ById<Button>(main, "Tab.Mail")); else main.Click(next);
            await World.SettleAsync(400); suite.Equal(Browse.Same(next.Key), main.Aim(), way == 0 ? "the Mail tab then opens the highlighted email, not the deleted one" : "clicking the highlighted row does the same");
        }

        // ---- The count on an email in Deleted Items ----
        await main.SubjectAsync("route 03", Mail.Route); var route = main.Rows.Last(r => !r.Header.Draft && !r.Header.Outgoing); await Run(MailCommand.Delete, route);
        const string lone = "Nothing else has this subject"; await w.DeliverAsync(Mail.Jonas, Mail.Sam, lone, "<p>Hello</p>"); await Latest(); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == lone), "the email", 20); await Run(MailCommand.Delete, main.Row(h => h.Subject == lone, lone));
        // Deleted emails aren't counted, so the title of one without any other leads nowhere and is no link.
        var bin = w.Desk.Work.Folder(Mail.Sam, FolderKind.Deleted)!; var deleted = new Place(ListScope.Folder(bin.Account, bin.Id));
        await main.NavigateAsync(deleted); await World.SettleAsync(150); await main.OpenAsync(main.Row(h => h.Subject == lone, lone)); await World.SettleAsync(900); suite.Check(!main.Reader.Count.IsVisible, "a deleted email without any other shows no count");
        {
            string id = route.Header.InternetMessageId, what = "a deleted email of a long correspondence";
            await main.NavigateAsync(deleted); await World.SettleAsync(150); var item = main.Row(h => h.InternetMessageId == id, what); await main.OpenAsync(item);
            // How many there are is counted on the side, and the link stands there once that is known.
            await World.UntilAsync(() => main.Reader.Count.IsVisible, "the count", 20); World.Click(main.Reader.Count); await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Subject, "the correspondence"); await World.SettleAsync(250);
            suite.Check(main.Reader.Row?.Key == item.Key && main.List.SelectedItem == null && main.Chosen.Single().Key == item.Key, $"the count on {what} keeps it open, and the toolbar acts on it", main.Aim());
            await main.TravelAsync(false); await World.UntilAsync(() => main.Place.Scope == deleted.Scope && main.Reader.Body.Shown == item.Key, "Deleted Items"); suite.Equal(Browse.Same(item.Key), main.Aim(), "Back returns to it in Deleted Items");
            await main.TravelAsync(true); await World.SettleAsync(250); suite.Equal(item.Key, main.Reader.Row?.Key, "and Forward shows it again");
        }

        // ---- The open email leaves the list ----
        await main.NavigateAsync(new Place(new ListScope(ScopeKind.Flagged))); await World.SettleAsync(150); var flagged = main.Rows[0]; await main.OpenAsync(flagged); await World.UntilAsync(() => main.Reader.Shows("Mark complete"), "the follow-up");
        World.Click(World.ById<Button>(main.Reader, "Bar.Mark complete")); await World.UntilAsync(() => main.Rows.All(r => r.Key != flagged.Key), "completion"); await World.SettleAsync(250);
        suite.Check(main.Reader.Row?.Key == flagged.Key && !main.Reader.Shows("Mark complete"), "completing a flag shows at once, though the email leaves Flagged");
        main.List.SelectMany(main.Rows.Take(2).ToList()); await World.SettleAsync(100); await w.Desk.SetFlagAsync(main.Chosen, new(FlagState.Complete)); await World.SettleAsync(400);
        suite.Check(!main.Shows("messages selected"), "completing several leaves no summary of them");
        var admin = w.Desk.Work.Mailbox.Folders.First(f => f.Account == Mail.Sam && f.Name == "Admin"); await main.NavigateAsync(new Place(ListScope.Folder(admin.Account, admin.Id))); await World.SettleAsync(150); int many = main.Rows.Count;
        main.List.SelectAll(); await World.SettleAsync(100); suite.Check(many > 1 && main.Shows($"{many} messages selected"), "a whole folder can be selected");
        await Commands.RunAsync(main, MailCommand.Delete, main.Chosen); await World.UntilAsync(() => main.Rows.Count == 0, "the empty folder"); await World.SettleAsync(250);
        suite.Check(!main.Shows("messages selected") && main.Chosen.Count == 0 && !main.CommandButton(MailCommand.Delete).IsEnabled, "deleting all of it leaves no summary and no target");

        // ---- Dragging several ----
        await Latest(); var three = main.Rows.Where(r => !r.Header.Outgoing && !r.Header.Draft && (r.Row.Copies?.Count ?? 0) == 0 && r.Key.Account == Mail.Sam).Take(3).ToArray(); main.List.SelectMany(three); await World.SettleAsync(100);
        main.Press(three[1], true); suite.Equal(3, main.List.SelectedItems.Count, "pressing one of several selected emails keeps them all"); var carried = main.Carried(three[1]);
        suite.Equal(string.Join(' ', three.Select(r => r.Key)), string.Join(' ', carried.Select(r => r.Key)), "so a drag takes them all along");
        main.Press(three[1], false); await World.SettleAsync(250); suite.Equal(Browse.Same(three[1].Key), main.Aim(), "releasing without a drag selects just that one");
        var outside = main.Rows.First(r => !three.Contains(r) && !r.Key.IsLocalDraft); suite.Equal(outside.Key, main.Carried(outside).Single().Key, "a drag from a row outside the selection takes only that row");
        await w.Desk.MoveAsync(carried, admin); await World.SettleAsync(400); suite.Equal(3, w.Service.Inspect(Mail.Sam).Count(i => i.Folder.Id == admin.Id), "dropping them moves every one");
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}

/// <summary>Search text is never lost, its scope is never misstated, and a partial answer completes itself.</summary>
sealed class SearchSafety : IChecks
{
    public string Area => "Search safety";
    public int Minimum => 22;
    public int Order => 12;

    public async Task RunAsync(Suite suite)
    {
        string profile; int found; ListScope began = ListScope.Latest;
        var w = await World.OpenAsync(suite, "typing", prefs: p => p.Theme = "Dark"); profile = w.Profile;
        await using (w)
        {
            var main = w.Main; await w.IndexedAsync();
            // ---- Letters typed while a search begins ----
            var random = new Random(11); var wrong = new List<string>();
            foreach (var word in new[] { "route", "matrix", "status", "report", "page", "design", "energy", "weekly" })
            {
                main.Query.Text = ""; await Browse.TypeAsync(main.Query, word, () => random.Next(110, 281)); await World.SettleAsync(700);
                if (main.Query.Text != word || main.Query.CaretIndex != word.Length || main.Place.Scope.Query != word) wrong.Add($"{word}: {main.Query.Text}, caret {main.Query.CaretIndex}, searched {main.Place.Scope.Query}");
                await main.LeaveSearchAsync(); await World.SettleAsync(120);
            }
            suite.Equal("", string.Join("; ", wrong), "typing at any pace keeps every letter, in order, and searches for the whole word");
            var stray = new List<string>();
            foreach (int pause in new[] { 120, 135, 150, 165, 180 })
            {
                main.Query.Text = "ro"; await Task.Delay(pause); main.Query.Text = ""; await World.SettleAsync(500);
                if (main.Place.Scope.Kind != ScopeKind.Latest || main.Query.Text != "") stray.Add($"{pause} ms: {main.Place.Scope.Kind} {main.Query.Text}");
            }
            suite.Equal("", string.Join("; ", stray), "a search emptied while it begins doesn't open after all");
            main.Query.Text = "size:>5MB"; await World.UntilAsync(() => main.ListSummary.Contains("isn't supported", StringComparison.Ordinal), "the note");
            suite.Check(main.ListSummary.StartsWith("No matches", StringComparison.Ordinal) && main.ListSummary.Contains("size: isn't supported", StringComparison.Ordinal), "a search term that isn't supported says so beside the count", main.ListSummary);
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "browsing-search-dark.png")); await main.LeaveSearchAsync();

            // ---- A search inside one subject ----
            await main.SubjectAsync("route 03", Mail.Route); began = main.Place.Scope; main.Query.Text = "page"; await World.UntilAsync(() => main.Place.Scope.Query == "page", "the search"); await World.SettleAsync(250); found = main.Rows.Count;
            int everywhere = (await w.Desk.Work.Mailbox.ListAsync(ListScope.Search("page"), BoxFilter.All, default)).Rows.Count, here = (await w.Desk.Work.Mailbox.ListAsync(ListScope.Search("page", began), BoxFilter.All, default)).Rows.Count;
            suite.Check(found > here && found == everywhere && main.Place.Scope.Within == null && main.ListSummary.Contains("in all mail", StringComparison.Ordinal), "a search begun inside one subject covers all mail", $"{found} shown, {everywhere} in all mail, {here} in the subject. {main.ListSummary}");
        }
        // 0.1.0 could keep a search to one subject, and a profile it left behind may still say so.
        await using (var again = await World.OpenAsync(suite, "typing", profile, p => { p.Theme = "Light"; p.StartWith = StartWith.LastPlace; foreach (string k in p.Places.Keys.ToArray()) p.Places[k] = p.Places[k] with { Scope = ListScope.Search("page", began), QueryScope = "Here" }; }))
        {
            var main = again.Main; await again.IndexedAsync(); await World.SettleAsync(300);
            suite.Equal(found, main.Rows.Count, "after a restart the same search is there"); suite.Equal("page", main.Query.Text, "with its text");
            suite.Check(main.ListSummary.Contains("in all mail", StringComparison.Ordinal) && main.Place.Scope.Within == null, "and a search that 0.1.0 kept to one subject opens as a search of all mail", main.ListSummary);
            suite.Check(!main.Shows("This subject") && !World.All<Button>(main).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Search.Scope"), "nothing offers to search one subject only");
            main.Query.Text = "page approved"; await World.UntilAsync(() => main.Place.Scope.Query == "page approved", "the refined search"); await World.SettleAsync(200);
            suite.Check(main.Place.Scope.Within == null && main.ListSummary.Contains("in all mail", StringComparison.Ordinal), "refining it still covers all mail", main.ListSummary);
            await main.LeaveSearchAsync(); await World.SettleAsync(250); suite.Equal(Mail.Route, main.ListTitle, "clearing it opens that subject"); suite.Equal("", main.Query.Text, "with an empty search box");
        }
        // Unless the owner wants the last place back, every start is the Inbox.
        await using (var fresh = await World.OpenAsync(suite, "typing", profile, p => p.StartWith = StartWith.Inbox))
        {
            await fresh.IndexedAsync(); await World.SettleAsync(300); var at = fresh.Main.Place;
            suite.Check(at.Scope.Kind == ScopeKind.Latest && at.Filter == BoxFilter.Inbox && fresh.Main.Query.Text == "", "a new start shows the latest mail in the Inbox, wherever the last one ended", $"{at.Scope.Kind}, {at.Filter}, “{fresh.Main.Query.Text}”");
        }

        // ---- A search made before every text is read, with one text that can't be ----
        string bad = ""; w = await World.OpenAsync(suite, "partial", prefs: p => p.Theme = "Light", prepare: s =>
        {
            var pages = s.Inspect(Mail.Sam).Where(i => i.Folder.Kind == FolderKind.Inbox && Mail.Parse(i.Mime) is { } m && ((m.TextBody ?? "") + m.HtmlBody).Contains("page", StringComparison.OrdinalIgnoreCase) && m.Subject?.Contains("page", StringComparison.OrdinalIgnoreCase) != true).OrderBy(i => i.Received).ToList();
            foreach (var i in pages.Skip(1).Take(6)) s.Faults.DelayContent(i.Key.Id, TimeSpan.FromSeconds(3)); s.Faults.FailContent(bad = pages[0].Key.Id, MailError.AccessDenied);
        });
        await using (w)
        {
            var main = w.Main; main.Query.Text = "page"; await World.UntilAsync(() => main.Place.Scope.Query == "page" && main.ListSummary.Contains("in all mail", StringComparison.Ordinal), "the first results"); int early = main.Rows.Count;
            suite.Check(!w.Desk.Work.Mailbox.Status.IndexComplete && main.ListSummary.Contains("so far. Still indexing", StringComparison.Ordinal), "a search made during indexing is labelled as partial", main.ListSummary);
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "browsing-partial-light.png"));
            var chosen = main.Rows.FirstOrDefault(r => !r.Key.IsLocalDraft); if (chosen != null) main.List.SelectedItem = chosen; var open = chosen?.Key;
            await World.UntilAsync(() => w.Desk.Work.Mailbox.Status.IndexComplete, "indexing", 60); suite.Check(true, "one text that can't be read doesn't keep indexing going");
            async Task<MessageList> Truth() => await w.Desk.Work.Mailbox.ListAsync(ListScope.Search("page"), BoxFilter.All, default);
            int all = (await Truth()).Rows.Count; await World.UntilAsync(() => main.Rows.Count == all && !main.ListSummary.Contains("indexing", StringComparison.Ordinal), "the results to complete themselves", 10);
            suite.Check(all > early, "the results complete themselves", $"{early} then {all}");
            suite.Check(main.ListSummary.StartsWith($"{all:N0} matches in all mail", StringComparison.Ordinal), "the count is shown", main.ListSummary); suite.Check(main.ListSummary.EndsWith("The text of 1 message could not be read.", StringComparison.Ordinal), "with what could not be read", main.ListSummary);
            suite.Equal(open, (main.List.SelectedItem as MessageItem)?.Key, "the email I chose meanwhile stays chosen");
            await World.UntilAsync(() => !w.Desk.Work.Mailbox.Status.Busy, "the sync"); await World.SettleAsync(200); suite.Check(!main.SyncText.Contains("Indexing", StringComparison.Ordinal), "and the status bar doesn't go on about indexing", main.SyncText);
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "browsing-unreadable-light.png"));
            main.Query.Text = "subject:route"; await World.UntilAsync(() => main.Place.Scope.Query == "subject:route", "the next search"); await World.SettleAsync(250);
            suite.Check(main.ListSummary.Contains("matches in all mail", StringComparison.Ordinal) && !main.ListSummary.Contains("read.", StringComparison.Ordinal), "a search of subjects isn't affected", main.ListSummary);
            main.Query.Text = "page"; await World.UntilAsync(() => main.Place.Scope.Query == "page", "the search again"); await World.SettleAsync(250);
            w.Service.Faults.Clear(); w.Clock.Advance(TimeSpan.FromHours(25)); await w.Desk.Work.Mailbox.SyncAsync(default);
            await World.UntilAsync(() => main.Rows.Any(r => r.Key.Id == bad), "the text that could be read later", 20); await World.SettleAsync(400);
            suite.Equal(all + 1, main.Rows.Count, "a text that can be read later joins the results"); suite.Check(!main.ListSummary.Contains("could not be read", StringComparison.Ordinal), "and the note goes", main.ListSummary);
        }
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}
