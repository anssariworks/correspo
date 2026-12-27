using System.Windows.Controls;
using System.Windows.Media;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Things an Outlook user relies on without thinking: "You replied to this message", overdue follow-ups, and a toolbar that acts on what is visible.</summary>
sealed class OutlookHabits : IChecks
{
    public string Area => "Outlook habits";
    public int Minimum => 25;
    public int Order => 19;

    static string Bare(string? id) => (id ?? "").Trim('<', '>', ' ');
    static string Bars(MainWindow main) => string.Join("\n", World.All<TextBlock>(main.Reader).Where(t => t.IsVisible).Select(t => t.Text));
    static Button? Link(MainWindow main) => World.All<Button>(main.Reader).FirstOrDefault(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Bar.Open reply");

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "habits", prefs: p => { p.Theme = "Light"; p.MarkRead = MarkRead.Never; p.HoldSeconds = 0; }); var main = w.Main; await w.IndexedAsync();

        // ---- The line that says I replied, and leads to that very reply ----
        await main.SubjectAsync("route 03", Mail.Route);
        var question = main.Row(h => h.From.Address == Mail.Tom && h.Preview.Contains("Shall I tell Halden", StringComparison.Ordinal), "Tom's question"); string asked = Bare(question.Header.InternetMessageId);
        var mine = main.Row(h => h.Outgoing && Bare(h.InReplyTo) == asked, "my reply to it").Key;
        await main.OpenAsync(question); await World.UntilAsync(() => Link(main) != null, "the link to my reply");
        suite.Check(Bars(main).Contains("You replied to this message on ", StringComparison.Ordinal), "an answered email says when I replied");
        suite.Check(question.Spoken.Contains("Replied", StringComparison.Ordinal), "a screen reader hears it in the list", question.Spoken);
        World.Click(Link(main)!); await World.UntilAsync(() => main.Reader.Body.Shown == mine, "my reply");
        suite.Equal(mine, main.Reader.Row!.Key, "Open reply shows exactly the reply to this email, though newer ones exist");
        suite.Equal(mine, (main.List.SelectedItem as MessageItem)?.Key, "and selects it in the list");
        await main.TravelAsync(false); await World.UntilAsync(() => main.Reader.Body.Shown == question.Key, "the question again");
        suite.Equal(question.Key, main.Reader.Row!.Key, "Back returns to the email I came from");

        await main.NavigateAsync(main.Place with { Filter = BoxFilter.Inbox }); await main.OpenAsync(main.Row(h => h.Key == question.Key, "the question in Inbox")); await World.UntilAsync(() => Link(main) != null, "the link");
        World.Click(Link(main)!); await World.UntilAsync(() => main.Reader.Body.Shown == mine, "my reply from Inbox");
        suite.Check(main.Place.Filter == BoxFilter.All && main.Reader.Row!.Key == mine, "it also works when the list shows received mail only");

        var open = main.Row(h => !h.Outgoing && !h.Draft && !h.Replied && !h.Forwarded, "an email I never answered"); await main.OpenAsync(open); await World.SettleAsync(200);
        suite.Check(!Bars(main).Contains("You replied", StringComparison.Ordinal), "an unanswered email says nothing of the kind");

        // A reply under a new subject lives in another folder and is still found.
        World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var view = await main.ComposerAsync(); view.SubjectBox.Text = "A different subject for the answer"; await view.Editor.TypeAsync("Answered elsewhere"); var id = view.Id;
        World.Click(view.SendButton); await World.UntilAsync(() => main.Drafts.All(d => d.Id != id) && w.Desk.Work.Outbox.Pending.All(p => p.Draft != id), "the sending", 20);
        await main.NavigateAsync(new Place(new ListScope(ScopeKind.Sent))); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "A different subject for the answer"), "the sent copy", 20);
        await main.SubjectAsync("route 03", Mail.Route); await World.UntilAsync(() => main.Row(h => h.Key == open.Key, "the email").Header.Replied, "its replied state", 20);
        await main.OpenAsync(main.Row(h => h.Key == open.Key, "the email")); await World.UntilAsync(() => Link(main) != null, "the link to the renamed reply");
        World.Click(Link(main)!); await World.UntilAsync(() => main.Reader.Row?.Header.Subject == "A different subject for the answer" && main.Reader.Body.Shown == main.Reader.Row.Key, "the renamed reply");
        suite.Equal(Bare(open.Header.InternetMessageId), Bare(main.Reader.Row!.Header.InReplyTo), "a reply sent under another subject is found by its reference");

        // ---- Follow-ups are due by day ----
        await main.SubjectAsync("route 03", Mail.Route); var now = w.Desk.Work.Now; var today = new DateTimeOffset(now.LocalDateTime.Date.AddMinutes(1));
        var task = main.Row(h => h.Key == open.Key, "the email"); await main.OpenAsync(task);
        MessageItem Task() => main.Row(h => h.Key == open.Key, "the email");
        await w.Desk.SetFlagAsync([task.Row], new(FlagState.Flagged, today)); await World.UntilAsync(() => Task().Header.Flag.State == FlagState.Flagged, "the flag"); await World.SettleAsync(150);
        suite.Check(!Task().Spoken.Contains("overdue", StringComparison.Ordinal) && !Bars(main).Contains("overdue", StringComparison.Ordinal), "a follow-up for today isn't late, whatever the hour");
        await w.Desk.SetFlagAsync([Task().Row], new(FlagState.Flagged, today.AddDays(-1))); await World.UntilAsync(() => Task().Header.Flag.Overdue(w.Desk.Work.Now), "yesterday's flag"); await World.SettleAsync(150);
        suite.Check(Task().Spoken.Contains("overdue", StringComparison.Ordinal), "one for yesterday is late in the list");
        suite.Check(Bars(main).Contains("This is overdue.", StringComparison.Ordinal), "and above the email");
        main.List.ScrollIntoView(Task()); await World.SettleAsync(120); var late = World.All<MessageRowView>(main).First(r => (r.DataContext as MessageItem)?.Key == open.Key);
        suite.Check(World.All<TextBlock>(late).Count(t => t.IsVisible && t.Text.Length > 1 && (t.Foreground as SolidColorBrush)?.Color == Palette.Of("Problem")) >= 2, "its name and time turn red, as in Outlook");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "habits-light.png"));
        await w.Desk.SetFlagAsync([Task().Row], new(FlagState.Complete)); await World.UntilAsync(() => Task().Header.Flag.State == FlagState.Complete, "completion"); await World.SettleAsync(120);
        suite.Check(Task().Spoken.Contains("Completed", StringComparison.Ordinal) && World.All<TextBlock>(late).All(t => t.Text.Length <= 1 || (t.Foreground as SolidColorBrush)?.Color != Palette.Of("Problem")), "completing it takes the red away");

        // ---- The toolbar never acts on mail that is out of sight ----
        var hidden = main.Reader.Row!.Key; var delete = main.CommandButton(MailCommand.Delete);
        suite.Check(delete.IsEnabled && main.Chosen.Count == 1, "Delete works on the open email");
        World.Click(World.ById<Button>(main, "Tab.Calendar")); await World.UntilAsync(() => main.CalendarShown, "the calendar"); await World.SettleAsync(150);
        suite.Check(!delete.IsEnabled && !main.CommandButton(MailCommand.Archive).IsEnabled && !main.CommandButton(MailCommand.ReplyAll).IsEnabled, "over the calendar, mail commands are off");
        suite.Check(main.CommandButton(MailCommand.NewMeeting) is { IsEnabled: true, IsVisible: true } && !main.CommandButton(MailCommand.New).IsVisible, "New event stands where New mail was");
        {
            // Not there at all, rather than a row of greyed-out buttons: the bar over the calendar holds only what works there.
            MailCommand[] mail = [MailCommand.Reply, MailCommand.ReplyAll, MailCommand.Forward, MailCommand.Delete, MailCommand.Archive, MailCommand.Move, MailCommand.Flag, MailCommand.ToggleRead, MailCommand.Categorise, MailCommand.Undo];
            var dead = mail.Where(c => main.CommandButton(c).IsVisible).ToList(); var greyed = World.All<Button>(main.CommandBar).Where(b => b.IsVisible && !b.IsEnabled).Select(System.Windows.Automation.AutomationProperties.GetName).ToList();
            var more = World.ById<Button>(main, "Command.More"); World.Click(more);
            IEnumerable<ContextMenu> Menus() => System.Windows.PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<System.Windows.DependencyObject>().SelectMany(World.All<ContextMenu>).Where(m => m.IsOpen && m.PlacementTarget == more);
            await World.UntilAsync(() => Menus().Any(), "More over the calendar"); var menu = Menus().First();
            var ids = menu.Items.OfType<MenuItem>().Select(i => System.Windows.Automation.AutomationProperties.GetAutomationId(i)).ToList(); bool edge = menu.Items[0] is Separator || menu.Items[^1] is Separator; menu.IsOpen = false; await World.SettleAsync(80);
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "calendar-bar-light.png"));
            suite.Check(dead.Count == 0 && greyed.Count == 0 && main.CommandButton(MailCommand.NewMeeting).IsVisible && !ids.Any(i => i is "Menu.Reply" or "Menu.Delete" or "Menu.Archive" or "Menu.Move" or "Menu.Open") && ids.Contains("Menu.People") && ids.Contains("Menu.OpenFile") && !edge,
                "Over the calendar the bar shows no command for an email, greyed out or not, and More offers only the places to go", $"still shown: {string.Join(", ", dead)}; greyed: {string.Join(", ", greyed)}; More: {string.Join(", ", ids)}");
        }
        await World.UntilAsync(() => main.StatusText.Length == 0, "the last notice to pass", 15); suite.Equal("", main.StatusText, "and the status bar doesn't count messages there");
        await Commands.RunAsync(main, MailCommand.Delete, main.Chosen); await World.SettleAsync(300);
        suite.Check(w.Service.Inspect(hidden.Account).Any(i => i.Key == hidden && i.Folder.Kind != FolderKind.Deleted), "and a delete that gets through has no target");
        World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(150);
        suite.Check(delete.IsEnabled && delete.IsVisible && main.CommandButton(MailCommand.Reply).IsVisible && main.Reader.Row?.Key == hidden, "back in Mail everything is as before");

        // ---- A practice mailbox that signs like its owner ----
        suite.Equal(0, (await w.Desk.Work.Drafts.SignaturesAsync(default)).Count, "a profile without a signature starts empty");
        await w.Desk.SignPracticeAsync(w.Desk.Work); var all = await w.Desk.Work.Drafts.SignaturesAsync(default); var made = all.Single(s => s.Id == w.Desk.Pref.SignedBy("practice", Mail.Sam).New);
        suite.Check(w.Desk.Pref.SignedBy("practice", Mail.Sam).Reply == made.Id && made.Images.Count == 2, "the practice owner's signature becomes the default for new mail and replies");
        var before = main.Compose; await w.Desk.ComposeAsync(main, ComposeMode.New, null, Mail.Sam); await World.UntilAsync(() => main.Compose is { Draft: not null } c && c != before && c.Editor.Ready, "the signed message", 20); await World.SettleAsync(400);
        suite.Equal("1 72 3", await main.Compose!.Editor.EvalAsync("[document.querySelectorAll('[data-signature]').length, ...[...document.querySelectorAll('[data-signature] img')].map(i => i.naturalWidth)].join(' ')"), "a new message holds it once, with both pictures");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "signed-new.png"));
        foreach (var s in all) await w.Desk.Work.Drafts.DeleteSignatureAsync(s.Id, default); await w.Desk.SignPracticeAsync(w.Desk.Work);
        suite.Equal(0, (await w.Desk.Work.Drafts.SignaturesAsync(default)).Count, "deleting it is final");
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}
