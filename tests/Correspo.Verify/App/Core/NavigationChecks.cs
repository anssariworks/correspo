using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Scenarios 2 and 3: searches that don't disturb each other, and a Back button that returns to exactly where the user was.</summary>
sealed class NavigationChecks : IChecks
{
    public string Area => "Navigation";
    public int Minimum => 36;
    public int Order => 12;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "nav"); var main = w.Main;
        await w.IndexedAsync();

        // The filter works inside one context and keeps the open email whenever it still qualifies.
        await main.SubjectAsync("route 03", Mail.Route);
        int all = main.Rows.Count;
        var received = main.Row(h => !h.Outgoing && h.From.Address == Mail.Marcus, "a message from Marcus");
        await main.OpenAsync(received);
        await main.NavigateAsync(main.Place with { Filter = BoxFilter.Inbox });
        suite.Check(main.Rows.Count > 0 && main.Rows.All(r => !r.Header.Outgoing), "Inbox shows received mail only");
        int inbox = main.Rows.Count;
        suite.Equal(received.Key, main.Reader.Row!.Key, "an email that still qualifies stays open");
        suite.Equal(received.Key, (main.List.SelectedItem as MessageItem)?.Key, "and stays selected");
        await main.NavigateAsync(main.Place with { Filter = BoxFilter.Sent });
        suite.Check(main.Rows.Count > 0 && main.Rows.All(r => r.Header.Outgoing), "Sent shows my mail only");
        suite.Equal(all, inbox + main.Rows.Count, "Inbox and Sent add up to All");
        suite.Equal(main.Rows[0].Key, main.Reader.Row!.Key, "an email that no longer qualifies gives way to the newest that does");

        // Back and Forward: subject, filter, selection, list position and reading position.
        await main.NavigateAsync(main.Place with { Filter = BoxFilter.All });
        var deep = main.Rows[^6]; main.List.ScrollTo(99999); await World.SettleAsync(80);
        await main.OpenAsync(deep);
        await main.Reader.Body.ScrollToAsync(140); await World.SettleAsync(60);
        double listAt = main.List.Offset, readAt = await main.Reader.OffsetAsync();
        suite.Check(listAt > 500, "the list is scrolled down before leaving");
        await main.NavigateAsync(new Place(ListScope.Latest));
        suite.Equal(ScopeKind.Latest, main.Place.Scope.Kind, "another view opens");
        await main.TravelAsync(false);
        await World.UntilAsync(() => main.Reader.Body.Shown == deep.Key, "the earlier email");
        await World.SettleAsync(120);
        suite.Equal(Mail.Route, main.ListTitle, "Back returns to the subject");
        suite.Equal(deep.Key, (main.List.SelectedItem as MessageItem)?.Key, "to the selected email");
        suite.Check(Math.Abs(main.List.Offset - listAt) < 2, "to the same place in the list", $"{listAt} then {main.List.Offset}");
        suite.Check(Math.Abs(await main.Reader.OffsetAsync() - readAt) < 2, "and the same line of the email", $"{readAt} then {await main.Reader.OffsetAsync()}");
        await main.TravelAsync(false);
        suite.Equal(BoxFilter.Sent, main.Place.Filter, "Back again returns to the filter before");
        await main.TravelAsync(true); await main.TravelAsync(true);
        suite.Equal(ScopeKind.Latest, main.Place.Scope.Kind, "Forward repeats the way out");
        suite.Check(!main.ForwardButton.IsEnabled && main.BackButton.IsEnabled, "Forward ends where the history ends");

        // The count beside a subject opens the whole correspondence around the email being read.
        var single = main.Row(h => h.Subject.Contains("Route", StringComparison.OrdinalIgnoreCase) || h.Subject.Contains("route", StringComparison.Ordinal), "a route email in Latest mail");
        await main.OpenAsync(single);
        await World.UntilAsync(() => main.Reader.Linked, "the count");
        World.Click(main.Reader.Count);
        await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Subject && main.Rows.Count > 1 && main.Rows.All(r => r.Row.SubjectId == main.Place.Scope.Id), "the whole correspondence");
        await World.SettleAsync(150);
        suite.Equal(single.Key, main.Reader.Row!.Key, "the count keeps the email I was reading");
        suite.Equal(BoxFilter.All, main.Place.Filter, "and shows received and sent together");

        // Subject search stays in its own corner, with a message open and with a draft open.
        var place = main.Place; var reading = main.Reader.Row.Key; int shown = main.Rows.Count;
        foreach (var text in new[] { "meridian", "meridian arabic", "", "no such subject at all" }) { main.SubjectQuery.Text = text; await World.SettleAsync(40); }
        suite.Check(main.SubjectList.Items.Count == 0 && main.Reader.Row.Key == reading && main.Rows.Count == shown && main.Place.Scope == place.Scope, "editing a subject search moves neither the list nor the email");
        main.SubjectQuery.Text = "العربية"; await World.SettleAsync(40);
        suite.Check(main.SubjectList.Items.Count > 0, "Arabic subjects are found");
        World.Click(World.ById<Button>(main.Reader, "Reader.Reply"));
        var compose = await main.ComposerAsync(); await compose.Editor.TypeAsync("Half a sentence");
        main.SubjectQuery.Text = "cove"; await World.SettleAsync(60); main.SubjectQuery.Text = "";
        suite.Check(main.Compose == compose && (await compose.Editor.HtmlAsync()).Contains("Half a sentence", StringComparison.Ordinal), "searching subjects leaves an open draft alone");
        World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(80);

        // Global search: one entry in the history however much is typed, exact return, combined terms, clear scope.
        await main.NavigateAsync(new Place(ListScope.Latest)); main.List.ScrollTo(700); await World.SettleAsync(60);
        double from = main.List.Offset; var origin = main.Reader.Row!.Key;
        foreach (var text in new[] { "p", "pa", "page", "page 14" }) { main.Query.Text = text; await World.SettleAsync(170); }
        await World.UntilAsync(() => main.Place.Scope is { Kind: ScopeKind.Search, Query: "page 14" } && main.Rows.Count > 0, "results");
        suite.Equal("Search results", main.ListTitle, "results are labelled as results");
        suite.Check(main.ListSummary.Contains("in all mail", StringComparison.Ordinal), "with their scope", main.ListSummary);
        suite.Equal(origin, main.Reader.Row!.Key, "results don't replace the open email by themselves");
        suite.Check(main.List.Offset < 1, "and start at the first one");
        await main.LeaveSearchAsync(); await World.SettleAsync(120);
        suite.Check(main.Place.Scope.Kind == ScopeKind.Latest && Math.Abs(main.List.Offset - from) < 2 && main.Query.Text == "", "clearing the search returns to the exact place it began");

        async Task<IReadOnlyList<MessageItem>> Search(string text)
        {
            main.Query.Text = text; await World.UntilAsync(() => main.Place.Scope.Query == text, "the search " + text); await World.SettleAsync(150); return main.Rows.ToList();
        }
        var combined = await Search("from:dana subject:route approved");
        suite.Check(combined.Count > 0 && combined.All(r => r.Header.From.Address == Mail.Dana && r.Header.Subject.Contains("route", StringComparison.OrdinalIgnoreCase)), "Outlook terms combine");
        var flagged = await Search("isflagged:yes");
        suite.Check(flagged.Count > 0 && flagged.All(r => r.Header.Flag.State == FlagState.Flagged), "a state can be searched for");
        var attached = await Search("attachment:v4 hasattachments:yes");
        suite.Check(attached.Count > 0 && attached.All(r => r.Header.AttachmentNames.Any(n => n.Contains("v4", StringComparison.OrdinalIgnoreCase))), "an attachment can be found by name");
        await main.NavigateAsync(main.Place with { Filter = BoxFilter.Sent });
        suite.Check(main.Rows.Count > 0 && main.Rows.All(r => r.Header.Outgoing) && main.Query.Text == "attachment:v4 hasattachments:yes", "the filter narrows a search and keeps its text");
        var none = await Search("zzyzx quux");
        suite.Check(none.Count == 0 && main.ListSummary.StartsWith("No matches", StringComparison.Ordinal), "an empty result says so", main.ListSummary);
        await main.LeaveSearchAsync();

        // The field in the title band searches all mail, wherever the search begins. Leaving it returns to where it began.
        await main.SubjectAsync("route 03", Mail.Route);
        var within = await Search("approved");
        int everywhere = (await w.Desk.Work.Mailbox.ListAsync(ListScope.Search("approved"), BoxFilter.All, default)).Rows.Count;
        suite.Check(within.Count == everywhere && within.Any(r => r.Row.SubjectName != Mail.Route) && main.Place.Scope.Within == null && main.ListSummary.Contains("in all mail", StringComparison.Ordinal), "a search begun inside a subject covers all mail", $"{within.Count} of {everywhere}. {main.ListSummary}");
        await main.LeaveSearchAsync();
        suite.Equal(Mail.Route, main.ListTitle, "and returns to it");

        // New mail and refresh never move the reader.
        main.SubjectQuery.Text = "";
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(80);
        var read = main.Rows[9]; await main.OpenAsync(read); main.List.ScrollTo(300); await main.Reader.Body.ScrollToAsync(60); await World.SettleAsync(80);
        int first = main.List.IndexAt(main.List.Offset); var top = main.Rows[first].Key; double into = main.List.Offset - main.List.TopOf(first); int count = main.Rows.Count;
        await w.DeliverAsync(Mail.Tom, Mail.Sam, "A new subject while reading", "<p>Hello Sam</p>");
        await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "A new subject while reading"), "the new message", 20);
        await World.SettleAsync(150);
        suite.Equal(count + 1, main.Rows.Count, "incoming mail joins the list");
        suite.Equal(read.Key, main.Reader.Row!.Key, "the open email stays");
        first = main.List.IndexAt(main.List.Offset); suite.Check(top == main.Rows[first].Key && Math.Abs(main.List.Offset - main.List.TopOf(first) - into) < 1.5, "and the rows under my eyes stay", $"{main.Rows[first].Key} for {top}, {main.List.Offset - main.List.TopOf(first):0.#} into it for {into:0.#}");
        await World.SettleAsync(400);
        suite.Check(main.SubjectList.Items.Cast<SubjectItem>().First().Folder.Name == "A new subject while reading", "its subject moves to the top of Latest activity");
        await main.SetOrderAsync(SubjectOrder.Alphabetical);
        var names = main.SubjectList.Items.Cast<SubjectItem>().Select(s => s.Folder.Name).ToList();
        suite.Check(names.SequenceEqual(names.OrderBy(n => n, StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering))), "subjects sort alphabetically on request");
        var there = main.Place.Scope; await main.NavigateAsync(new Place(ListScope.Latest)); main.Press(Key.Left, ModifierKeys.Alt, MainWindow.PressFrom.List); await World.UntilAsync(() => main.Place.Scope == there, "the way back"); main.Press(Key.Right, ModifierKeys.Alt, MainWindow.PressFrom.List); await World.UntilAsync(() => main.Place.Scope == ListScope.Latest, "the way forward"); suite.Check(true, "Alt+Left goes back to where the user was, and Alt+Right forward again");
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}

/// <summary>Scenario 4: answers that arrive late, fail or overtake each other. The pane must never show one email under another's header.</summary>
sealed class RaceChecks : IChecks
{
    public string Area => "Races";
    public int Minimum => 12;
    public int Order => 13;

    public async Task RunAsync(Suite suite)
    {
        // Every body in this subject takes its own time from the first request on, so answers overtake each other. One never comes.
        var random = new Random(7); string broken = "";
        await using var w = await World.OpenAsync(suite, "race", prepare: s =>
        {
            var story = s.Inspect(Mail.Sam).Where(i => Mail.Parse(i.Mime).Subject?.Contains("Design route 03", StringComparison.Ordinal) == true).ToList();
            foreach (var i in story) s.Faults.DelayContent(i.Key.Id, TimeSpan.FromMilliseconds(random.Next(20, 420)));
            broken = story[^4].Key.Id; s.Faults.FailContent(broken, MailError.NotFound);
        });
        var main = w.Main; await w.UnkeptAsync();
        await main.SubjectAsync("route 03", Mail.Route);
        var items = main.Rows.Where(r => !r.Header.Draft).Take(40).ToList();

        int wrong = 0, frames = 0, waiting = 0; bool watching = true;
        var watch = Task.Run(async () =>
        {
            while (watching)
            {
                await main.Dispatcher.InvokeAsync(() =>
                {
                    frames++;
                    var row = main.Reader.Row; var shown = main.Reader.Body.Shown;
                    if (row != null && shown != null && shown != row.Key) wrong++;
                    if (row != null && main.Reader.Content is { } c && c.Key != row.Key) wrong++;
                    if (row != null && main.Reader.IsVisible && shown == null) waiting++;
                });
                await Task.Delay(3);
            }
        });
        for (int i = 0; i < 60; i++) { main.List.SelectedItem = items[random.Next(items.Count)]; await Task.Delay(random.Next(5, 130)); }
        var last = items.First(i => i.Key.Id != broken && i.Header.From.Address == Mail.Marcus); await main.OpenAsync(last);
        watching = false; await watch;
        suite.Check(frames > 150, "the pane was watched throughout", frames + " looks");
        suite.Check(waiting > 10, "bodies really arrived late", waiting + " looks at a header still waiting for its body");
        suite.Equal(0, wrong, "no header ever stood above another email's body or files");
        suite.Equal(last.Key, main.Reader.Body.Shown, "the last choice wins");
        string text = await main.Reader.Body.VisibleTextAsync(), expected = last.Header.Preview[..Math.Min(18, last.Header.Preview.Length)];
        suite.Check(string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Contains(expected, StringComparison.Ordinal), "and its words are the ones on screen", expected);

        var lost = items.First(i => i.Key.Id == broken); main.List.SelectedItem = lost;
        await World.UntilAsync(() => World.All<TextBlock>(main.Reader).Any(t => t.Text == "This message could not be loaded" && t.IsVisible), "the failure notice");
        suite.Check(main.Reader.Row!.Key == lost.Key && main.Reader.Body.Shown == null && main.Reader.Files.Items.Count == 0, "a body that fails shows its own header, no body and no files");
        w.Service.Faults.Clear(); World.Click(World.All<Button>(main.Reader).First(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetName(b) == "Try again"));
        await World.UntilAsync(() => main.Reader.Body.Shown == lost.Key, "the retry");
        suite.Check(true, "and Try again loads it");

        // Commands act on the email they were pressed on, even when the selection moves before the reply opens.
        var target = main.Row(h => h.From.Address == Mail.Dana, "Dana"); await main.OpenAsync(target);
        World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); main.List.SelectedItem = items.First(i => i.Header.From.Address != Mail.Dana);
        await World.UntilAsync(() => main.Drafts.Count > 0, "the reply");
        var draft = (await w.Desk.Work.Drafts.GetAsync(main.Drafts[^1].Id, default))!;
        suite.Equal(target.Key, draft.Source, "a reply belongs to the email its button was on");
        suite.Equal(Mail.Dana, string.Join(",", draft.To.Select(t => t.Address)), "and goes to that sender");
        World.Click(World.ById<Button>(main, "Tab.Mail"));

        // Lists: only the newest request may fill the list.
        var names = new[] { "Weekly status", "Cove Energy | AR26 | Materiality matrix", Mail.Route };
        foreach (var name in names.Concat(names)) { main.SubjectList.SelectedItem = main.SubjectList.Items.Cast<SubjectItem>().FirstOrDefault(s => s.Folder.Name == name); await Task.Delay(8); }
        await World.UntilAsync(() => main.ListTitle == Mail.Route && main.Rows.Count > 40, "the last subject"); await World.SettleAsync(200);
        suite.Check(main.Rows.All(r => r.Row.SubjectName == Mail.Route), "quick changes of subject end on the last one");
        suite.Equal(main.Place.Selected, main.Reader.Row?.Key, "with its own email open");
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}
