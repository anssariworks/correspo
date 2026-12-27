using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Windows.Controls;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>
/// Which mail of the practice mailbox forms a subject folder, in the real window: invitations, answers to them and mail without a
/// subject stay out of the subjects browser and stay everywhere else, and a notice sits with the email it speaks about.
/// </summary>
sealed class PracticeSubjectChecks : IChecks
{
    public string Area => "Practice subjects";
    public int Minimum => 45;
    public int Order => 24;

    /// <summary>The folders that 0.1.0 listed for this mailbox and that are no subjects.</summary>
    static readonly string[] Gone =
    [
        "Accepted: Cove Energy | Weekly design call", "Accepted: Meridian Bank | AR26 | Page turn", "Accepted: Northline stand-up", "Cancelled: Solaria Foods | Photo review",
        "New Time Proposed: Tarn Water | Cover review", "Tentative: Cove Energy | Weekly design call", "Tentative: Tarn Water | Site call", "Updated: Cove Energy | Weekly design call",
        "Cove Energy | Weekly design call", "Meridian Bank | AR26 | Page turn", "Meridian Bank | AR26 | Sign-off meeting", "Northline stand-up", "Solaria Foods | Photo review", "Tarn Water | Cover review", "Tarn Water | Site call",
        "Undeliverable: Old address for Marcus", "(No subject)", ""
    ];
    const string StandUp = "Northline stand-up", Address = "Old address for Marcus";
    static readonly Regex Prefixed = new(@"^\s*(accepted|declined|tentative|tentatively accepted|new time proposed|cancell?ed|undeliverable|automatic reply)\s*:", RegexOptions.IgnoreCase);
    static bool Meeting(MessageHeader h) => h.Kind is ItemKind.MeetingRequest or ItemKind.MeetingResponse or ItemKind.MeetingCancelled;

    public async Task RunAsync(Suite suite)
    {
        await Rule(suite);
        await BreakSubjects(suite);
    }

    // ---- Review "BreakSubjects": attacks on the subject rule in the real window -----------------------------------------
    // Added by the adversarial review of this round. The checks marked DEFECT failed when they were written and describe what the
    // owner must find; the others are attacks the window withstood and stay as protection. None of them may be weakened to pass.
    static async Task BreakSubjects(Suite suite)
    {
        const string Workshop = "Cancelled: Friday's workshop", Plan = "Zebra crossing plan";
        string profile; MessageKey inviteKey;
        {
            await using var w = await World.OpenAsync(suite, "subjects-review", prefs: p => p.Theme = "Light"); var main = w.Main; var box = w.Desk.Work.Mailbox;
            await w.IndexedAsync(); profile = w.Profile;
            List<SubjectFolder> Shown() => main.SubjectList.Items.Cast<SubjectItem>().Select(s => s.Folder).ToList();
            async Task<IReadOnlyList<MessageRow>> List(ListScope scope) => (await box.ListAsync(scope, BoxFilter.All, default)).Rows;
            async Task<ComposeView> Press(string button, ComposeView? last) { World.Click(World.ById<Button>(main.Reader, "Reader." + button)); return await main.ComposerAsync(last); }
            async Task Discard(ComposeView view) { await w.Desk.DiscardAsync(view.Id, w.Desk.Work); await World.UntilAsync(() => main.Compose == null, "the draft to go"); await World.SettleAsync(200); }
            async Task Latest() { await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(200); }
            var latest = await List(ListScope.Latest);
            var invite = latest.Single(r => r.Header.Kind == ItemKind.MeetingRequest && r.Header.Subject == StandUp); inviteKey = invite.Key;
            var accepted = latest.Single(r => r.Header.Subject == "Accepted: " + StandUp); var bounce = latest.Single(r => r.Header.Subject == "Undeliverable: " + Address);

            // ---- Every command acts on the email that is open, also when that email has no subject ------------------------
            await Latest(); await main.OpenAsync(main.Row(h => h.Key == invite.Key, "the stand-up invitation")); await World.SettleAsync(200);
            var view = await Press("Reply", null);
            suite.Check(view.Draft!.Source == invite.Key && view.SubjectBox.Text == "RE: " + StandUp, "review: Reply on an invitation that is open from Latest mail answers that invitation", $"{view.Draft.Source} {view.SubjectBox.Text}");
            await Discard(view);
            var flagged = (await List(new(ScopeKind.Flagged))).Select(r => r.Key).ToHashSet();
            await Commands.RunAsync(main, MailCommand.ToggleFlag, main.Chosen); await World.SettleAsync(300);
            var now = (await List(new(ScopeKind.Flagged))).Select(r => r.Key).ToHashSet();
            suite.Check(now.Count == flagged.Count + 1 && now.Except(flagged).Single() == invite.Key && main.Reader.Row?.Key == invite.Key, "review: Flag flags that invitation and nothing else, and it is listed under Flagged", $"{flagged.Count} then {now.Count}");
            await Commands.RunAsync(main, MailCommand.ClearFlag, main.Chosen); await World.SettleAsync(300);
            main.ListSearch.Box.Text = "stand-up"; await World.UntilAsync(() => main.Narrow == "stand-up", "the search of this list"); await World.SettleAsync(200);
            suite.Check(main.Rows.Any(r => r.Key == invite.Key) && main.Rows.Any(r => r.Key == accepted.Key) && main.Reader.Row?.Key == invite.Key, "review: 'Search this list' in Latest mail finds the invitation and the answer to it, and leaves the open email alone", string.Join(" / ", main.Rows.Select(r => r.Header.Subject)));
            main.ListSearch.Box.Text = ""; await World.UntilAsync(() => main.Narrow.Length == 0, "the end of the search"); await World.SettleAsync(200);

            // ---- A notice beside its email: each command takes the one that is open ------------------------------------------
            await main.SubjectAsync("old address", Address); main.SubjectQuery.Text = ""; await World.SettleAsync(200);
            var email = main.Row(h => h.Kind == ItemKind.Mail && h.Outgoing, "the email that failed"); var home = Shown().Single(f => f.Name == Address);
            var failure = main.Row(h => h.Key == bounce.Key, "the delivery failure"); await main.OpenAsync(failure); await World.SettleAsync(200);
            view = await Press("Reply", view);
            suite.Check(view.Draft!.Source == bounce.Key && view.SubjectBox.Text == "RE: Undeliverable: " + Address && Commands.Obstacle(w.Desk, MailCommand.Recall, [failure.Row]) == "Only messages you sent can be recalled." && Commands.Obstacle(w.Desk, MailCommand.Recall, [email.Row]) == null,
                "review: beside its email, Reply on the delivery failure answers the failure, and a recall is offered for the email only", $"{view.Draft.Source} {view.SubjectBox.Text}");
            await Discard(view);
            await main.OpenAsync(main.Row(h => h.Key == email.Key, "the email that failed")); await World.SettleAsync(200);
            view = await Press("Forward", view);
            suite.Check(view.Draft!.Source == email.Key && view.SubjectBox.Text == "FW: " + Address, "review: and Forward on the email forwards the email, not the notice under the same subject", $"{view.Draft.Source} {view.SubjectBox.Text}");
            await Discard(view);

            // DEFECT. Deleting moves the email to Deleted Items. The subject leaves the sidebar, and its notice must not lead to it any more.
            await Commands.RunAsync(main, MailCommand.Delete, [email.Row]); await World.UntilAsync(() => Shown().All(f => f.Id != home.Id), "the subject to leave the sidebar", 20); await World.SettleAsync(300);
            await Latest(); var left = main.Row(h => h.Key == bounce.Key, "the delivery failure in Latest mail");
            suite.Check(left.Row.SubjectId.Length == 0 && Commands.Obstacle(w.Desk, MailCommand.WholeSubject, [left.Row]) == Commands.NoSubject,
                "review: once the email that failed is deleted, its delivery failure names no subject and offers no correspondence, like the sidebar", $"the sidebar has no '{Address}', the row still names '{left.Row.SubjectName}' and 'Whole correspondence' says: {Commands.Obstacle(w.Desk, MailCommand.WholeSubject, [left.Row]) ?? "available"}");
            await Commands.RunAsync(main, MailCommand.Undo, []); await World.UntilAsync(() => Shown().Any(f => f.Id == home.Id && f.Count == 2), "the subject to return", 20);
            suite.Check(await box.SubjectOfAsync(bounce.Key, default) == home.Id && await box.SubjectOfAsync(email.Key, default) == home.Id, "review: Undo brings the email back, and the subject with the email and its notice");

            // DEFECT. The owner cancels a workshop by email and gets an answer. Both are correspondence.
            var draft = await main.WriteAsync(Workshop); var id = draft.Id; World.Click(draft.SendButton);
            await World.UntilAsync(() => main.Drafts.All(d => d.Id != id), "the draft to leave", 20); await World.UntilAsync(() => w.Desk.Work.Outbox.Pending.All(p => p.Draft != id), "the outbox", 20);
            await box.SyncAsync(default); await World.SettleAsync(300);
            var own = (await List(new(ScopeKind.Sent))).Single(r => r.Header.Subject == Workshop);
            await w.SendAsync(Mail.Dana, Mail.Sam, "RE: " + Workshop, "What a pity. Shall we move it to Monday?", shape: m => m.InReplyTo = own.Header.InternetMessageId.Trim('<', '>'));
            await box.SyncAsync(default); await World.SettleAsync(600);
            var reply = (await List(ListScope.Latest)).Single(r => r.Header.Subject == "RE: " + Workshop && !r.Header.Outgoing);
            string? mine = await box.SubjectOfAsync(own.Key, default), theirs = await box.SubjectOfAsync(reply.Key, default);
            await Latest(); await main.OpenAsync(main.Row(h => h.Key == own.Key, "my own email about the workshop")); await World.SettleAsync(500);
            var listed = Shown().FirstOrDefault(f => f.Id == theirs);
            suite.Check(own.Header.Kind == ItemKind.Mail && mine != null && mine == theirs && Shown().SingleOrDefault(f => f.Id == mine)?.Count == 2 && main.Reader.Linked,
                "review: an email the owner wrote as 'Cancelled: Friday's workshop' and the reply to it are one subject of two in the sidebar, and its title leads there",
                $"my email: {(mine == null ? "no subject, plain title" : "a subject")}; the reply: {(listed == null ? "no subject" : $"'{listed.Name}' {listed.Count}")}");

            // Plain mail that only reads like an answer to an invitation, about nothing the calendar knows: a bank wrote it, or a person.
            const string Payment = "Declined: card payment at Souq";
            await w.DeliverAsync(Mail.Dana, Mail.Sam, Payment, "<p>Your card payment was declined.</p>");
            await World.UntilAsync(() => Shown().Any(f => f.Name == Payment), "the subject of the declined payment", 20); await World.SettleAsync(300);
            var payment = (await List(ListScope.Latest)).Single(r => r.Header.Subject == Payment);
            suite.Check(payment.Header.Kind == ItemKind.Mail && Shown().Single(f => f.Name == Payment) is { Count: 1 } paid && payment.SubjectId == paid.Id && Commands.Obstacle(w.Desk, MailCommand.WholeSubject, [payment]) == null,
                "review: an email that arrives as 'Declined: card payment at Souq' has its subject in the sidebar under its whole title", string.Join(" / ", Shown().Take(3).Select(f => $"{f.Name} {f.Count}")));
            // For the eye: both subjects at the top of the sidebar, and my own email with its title as the link to the two.
            Directory.CreateDirectory(suite.Evidence); double wide = main.Width;
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "subjects-titled-light.png"));
            w.Desk.Pref.Theme = "Dark"; w.Desk.Pref.DarkMessages = true; w.Desk.Restyle(); await World.SettleAsync(400);
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "subjects-titled-dark.png"));
            main.Width = 960; await World.SettleAsync(400);
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "subjects-titled-960-dark.png"));
            main.Width = wide; w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(400);

            // ---- An automatic reply that gets its email while it is open ---------------------------------------------------
            await w.DeliverAsync(Mail.Marcus, Mail.Sam, "Automatic reply: " + Plan, "<p>I am away until Monday.</p>");
            await Latest(); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Automatic reply: " + Plan), "the automatic reply", 20);
            var notice = main.Row(h => h.Subject == "Automatic reply: " + Plan, "the automatic reply"); await main.OpenAsync(notice); await World.SettleAsync(300);
            bool alone = !main.Reader.Linked && notice.Row.SubjectId.Length == 0;
            await w.DeliverAsync(Mail.Marcus, Mail.Sam, Plan, "<p>Here is the plan.</p>");
            await World.UntilAsync(() => Shown().Any(f => f.Name == Plan && f.Count == 2), "the subject of the plan", 20); await World.SettleAsync(500);
            await main.OpenAsync(main.Row(h => h.Key == invite.Key, "the stand-up invitation")); await World.SettleAsync(500);
            suite.Check(alone && !main.Reader.Linked && main.Reader.HeaderSubject == StandUp, "review: an automatic reply without its email has a plain title, and after its email arrived an invitation opened next still has one", $"{alone} {main.Reader.Linked}");
            await main.OpenAsync(main.Row(h => h.Key == notice.Key, "the automatic reply")); await World.UntilAsync(() => main.Reader.Linked, "the link of the automatic reply"); await World.SettleAsync(200);
            suite.Equal("Show all 2 emails in this subject", AutomationProperties.GetName(main.Reader.Count), "review: and the automatic reply itself now leads to the subject of two");

            // ---- Back and a restart with an email open that has no subject ---------------------------------------------------
            await main.OpenAsync(main.Row(h => h.Key == invite.Key, "the stand-up invitation")); await World.SettleAsync(200);
            await main.SubjectAsync("route 03", Mail.Route); main.SubjectQuery.Text = "";
            await main.TravelAsync(false); await World.UntilAsync(() => main.Reader.Body.Shown == invite.Key, "the invitation again"); await World.SettleAsync(200);
            suite.Check(main.Place.Scope.Kind == ScopeKind.Latest && main.Reader.Row?.Key == invite.Key && (main.List.SelectedItem as MessageItem)?.Key == invite.Key, "review: Back returns to the invitation in Latest mail, open and selected", main.Aim());
            await w.CloseAsync();
        }
        {
            await using var w = await World.OpenAsync(suite, "subjects-review", profile: profile, prefs: p => { p.Theme = "Light"; p.StartWith = StartWith.LastPlace; }); var main = w.Main;
            await World.UntilAsync(() => main.Reader.Row != null, "the email of the last session"); await World.SettleAsync(400);
            suite.Check(main.Place.Scope.Kind == ScopeKind.Latest && main.Reader.Row?.Key == inviteKey && (main.List.SelectedItem as MessageItem)?.Key == inviteKey && !main.Reader.Linked, "review: after a restart the invitation is open again in Latest mail, selected, with a plain title", main.Aim());
            await w.CloseAsync();
        }
        {
            // DEFECT. 0.1.0 kept an invitation in a subject folder of its own. The owner closed 0.1.0 with that folder open. The folder no longer exists.
            await using var w = await World.OpenAsync(suite, "subjects-review", profile: profile, prefs: p => { p.Theme = "Light"; p.StartWith = StartWith.LastPlace; p.Places[Workspace.Practice] = new Place(ListScope.Subject(Guid.NewGuid().ToString("N")), Selected: inviteKey); }); var main = w.Main;
            await World.UntilAsync(() => main.Reader.Row is { } open && main.Reader.Body.Shown == open.Key, "an email after the upgrade", 20); await World.SettleAsync(600);
            suite.Check(main.Reader.Row?.Key == inviteKey, "review: when the subject that was open no longer exists after the upgrade, the email that was open in it is open again",
                $"the list is {main.ListTitle} and the open email is '{main.Reader.Row?.Header.Subject}'");
            suite.Equal(0, World.Unhandled.Count, "review: no unhandled errors");
        }
    }

    async Task Rule(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "subjects", prefs: p => p.Theme = "Light"); var main = w.Main; var box = w.Desk.Work.Mailbox;
        await w.IndexedAsync();
        string Shot(string name) => Path.Combine(suite.Evidence, name + ".png");
        static IEnumerable<SubjectFolder> Lined(IReadOnlyList<SubjectFolder> all) => SubjectItem.Group(all, false).Select(g => g.Folder);
        List<SubjectFolder> Shown() => main.SubjectList.Items.Cast<SubjectItem>().Select(s => s.Folder).ToList();
        async Task<IReadOnlyList<MessageRow>> List(ListScope scope) => (await box.ListAsync(scope, BoxFilter.All, default)).Rows;

        // ---- What the subjects browser lists -------------------------------------------------------------------------
        var folders = await box.SubjectsAsync(SubjectOrder.Alphabetical, default); var byId = folders.ToDictionary(f => f.Id);
        Directory.CreateDirectory(suite.Evidence);
        await File.WriteAllLinesAsync(Path.Combine(suite.Evidence, "practice-subjects.txt"), folders.Select(f => $"{f.Count,3} {f.Unread,2}  {f.Name}{(f.Ambiguous ? "  [" + f.Context + "]" : "")}"));
        suite.Metric("Practice subject folders", folders.Count.ToString());
        suite.Equal("", string.Join(" / ", folders.Select(f => f.Name).Intersect(Gone)), "the folders that 0.1.0 made of invitations, answers, cancellations, a delivery failure and blank subjects are not listed");
        suite.Equal("", string.Join(" / ", folders.Where(f => f.Name.Trim().Length == 0 || Prefixed.IsMatch(f.Name)).Select(f => f.Name)), "no subject is named after an answer to an invitation or a notice, and none is without a name");
        suite.Check(folders.Count > 40 && folders.Any(f => f.Name == Mail.Route && f.Count > 40) && folders.Any(f => f.Name == "Weekly status"), "the correspondence is all still listed", folders.Count.ToString());
        suite.Equal(string.Join('|', Lined(await box.SubjectsAsync(SubjectOrder.LatestActivity, default)).Select(f => f.Id)), string.Join('|', Shown().Select(f => f.Id)), "the sidebar shows exactly the subjects the mailbox lists, in the same order, and those that share a name as one");
        suite.Check(Shown().Zip(Shown().Skip(1)).All(p => p.First.Latest >= p.Second.Latest), "by latest activity");

        // ---- Where the rest is -------------------------------------------------------------------------------------------
        var latest = await List(ListScope.Latest);
        var outside = latest.Where(r => r.SubjectId.Length == 0).ToList();
        string Keys(IEnumerable<MessageRow> rows) => string.Join(' ', rows.Select(r => r.Key.Id).Order(StringComparer.Ordinal));
        suite.Equal(Keys(latest.Where(r => Meeting(r.Header) || SubjectText.Display(r.Header.Subject).Length == 0)), Keys(outside), "in Latest mail, exactly the meeting messages and the mail without a subject belong to no subject");
        int requests = outside.Count(r => r.Header.Kind == ItemKind.MeetingRequest), answers = outside.Count(r => r.Header.Kind == ItemKind.MeetingResponse), cancelled = outside.Count(r => r.Header.Kind == ItemKind.MeetingCancelled), blank = outside.Count(r => !Meeting(r.Header));
        suite.Check(requests > 0 && answers > 0 && cancelled > 0 && blank > 0, "the practice mailbox has every kind of them: invitations, answers, a cancellation and blank subjects", $"{requests} invitations, {answers} answers, {cancelled} cancelled, {blank} blank");
        suite.Metric("Practice mail outside the subjects", $"{requests} invitations, {answers} answers, {cancelled} cancelled, {blank} without a subject");
        suite.Check(outside.All(r => r.SubjectName.Length == 0), "and they carry no subject name that a list could show");
        suite.Equal("", string.Join(" / ", latest.Where(r => r.SubjectId.Length > 0 && !(byId.TryGetValue(r.SubjectId, out var f) && f.Name == r.SubjectName)).Select(r => r.Header.Subject)), "every other email names a subject that is listed");

        var wrong = new List<string>();
        foreach (var f in folders)
        {
            var rows = (await List(ListScope.Subject(f.Id))).Where(r => !r.Header.Draft).ToList();
            if (rows.Count != f.Count || rows.Count(r => r.Header.Unread) != f.Unread || rows.Max(r => r.Header.Received) != f.Latest || rows.Any(r => Meeting(r.Header))) wrong.Add($"{f.Name}: {f.Count}/{rows.Count}, {f.Unread}/{rows.Count(r => r.Header.Unread)}");
        }
        suite.Equal("", string.Join(" / ", wrong), "each subject's count, unread count and latest activity are those of the mail it lists, and it lists no meeting message");
        suite.Equal(latest.Count(r => r.SubjectId.Length > 0 && !r.Header.Draft), folders.Sum(f => f.Count), "the counts in the sidebar add up to the mail in Latest that has a subject");

        var bounce = latest.Single(r => r.Header.Subject == "Undeliverable: " + Address); var home = folders.Single(f => f.Name == Address);
        suite.Check(bounce.SubjectId == home.Id && bounce.SubjectName == Address && home is { Count: 2, Unread: 1 }, "the delivery failure is filed with the email that failed, and counted there", $"{bounce.SubjectName} {home.Count} {home.Unread}");

        var invite = latest.Single(r => r.Header.Kind == ItemKind.MeetingRequest && r.Header.Subject == StandUp); var accepted = latest.Single(r => r.Header.Subject == "Accepted: " + StandUp);
        suite.Check((await List(ListScope.Folder(invite.Key.Account, invite.Header.FolderId))).Any(r => r.Key == invite.Key) && (await List(ListScope.Folder(accepted.Key.Account, accepted.Header.FolderId))).Any(r => r.Key == accepted.Key), "an invitation and an answer are in their mail folders");
        var unread = await List(new(ScopeKind.Unread));
        suite.Check(outside.Any(r => r.Header.Unread) && outside.Where(r => r.Header.Unread).All(r => unread.Any(u => u.Key == r.Key)), "the unread ones are in Unread");
        var found = await List(ListScope.Search("stand-up"));
        suite.Check(found.Any(r => r.Key == invite.Key) && found.Any(r => r.Key == accepted.Key), "and search finds them", Keys(found));

        // ---- Searching subjects --------------------------------------------------------------------------------------------
        async Task<string> Browse(string text) { main.SubjectQuery.Text = text; await World.SettleAsync(200); return string.Join('|', Shown().Select(f => f.Name)); }
        suite.Equal("||", $"{await Browse("accepted")}|{await Browse("stand-up")}|{await Browse("no subject")}", "the subject search finds no answer, no invitation and no blank subject");
        suite.Equal(Address, await Browse("old address"), "and finds a subject once, not once more for its delivery failure");
        await Browse("");
        await main.SetOrderAsync(SubjectOrder.Alphabetical);
        suite.Equal(string.Join('|', Lined(folders).Select(f => f.Name)), string.Join('|', Shown().Select(f => f.Name)), "A to Z lists the same subjects, with no row of blank subjects at the end");
        await main.SetOrderAsync(SubjectOrder.LatestActivity);

        // ---- An invitation in the window -----------------------------------------------------------------------------------
        await main.NavigateAsync(new Place(ListScope.Latest));
        var row = main.Row(h => h.Key == invite.Key, "the stand-up invitation"); await main.OpenAsync(row);
        suite.Equal(Commands.NoSubject, Commands.Obstacle(w.Desk, MailCommand.WholeSubject, [row.Row]), "the correspondence of an invitation can't be asked for, and the reason is given");
        MenuItem Whole(MessageRow r) => Commands.Menu(main, [r]).OfType<MenuItem>().Single(m => AutomationProperties.GetAutomationId(m) == "Menu.WholeSubject");
        suite.Check(Whole(row.Row) is { IsEnabled: false } item && (string)item.ToolTip == Commands.NoSubject && Whole(main.Row(h => h.Key == bounce.Key, "the delivery failure").Row).IsEnabled,
            "its menu shows 'Whole correspondence' unavailable with that reason, and available for a notice that has a subject");
        await main.OpenSubjectAsync(row.Row); await World.SettleAsync(200);
        suite.Check(main.Place.Scope.Kind == ScopeKind.Latest && main.Reader.Row?.Key == invite.Key && main.StatusText == Commands.NoSubject, "asking anyway leaves the list and the open email alone and says why", $"{main.Place.Scope.Kind} {main.StatusText}");
        await World.ShotAsync(main, Shot("subjects-invitation-light"));

        // A notice or a reminder brings the user to exactly one email. Without a subject, that is among the latest mail.
        await main.SubjectAsync("route 03", Mail.Route); var route = main.Place.Scope;
        main.Bring(invite.Key);
        await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Latest && main.Reader.Row?.Key == invite.Key && main.Reader.Body.Shown == invite.Key, "the invitation among the latest mail");
        await World.SettleAsync(200);
        suite.Check((main.List.SelectedItem as MessageItem)?.Key == invite.Key && main.ListTitle == "Latest mail" && !main.StatusText.Contains("no longer", StringComparison.Ordinal), "a notice about an invitation opens it in Latest mail, selected", $"{main.ListTitle} / {main.StatusText}");
        await main.TravelAsync(false);
        suite.Check(main.Place.Scope == route && main.ListTitle == Mail.Route, "and Back returns to where the user was", main.ListTitle);
        main.Bring(bounce.Key);
        await World.UntilAsync(() => main.Place.Scope.Kind == ScopeKind.Subject && main.Place.Scope.Id == home.Id && main.Reader.Row?.Key == bounce.Key, "the delivery failure in its subject");
        await World.SettleAsync(200);
        suite.Check(main.ListTitle == Address && main.Rows.Count == 2, "a notice about a delivery failure opens it beside the email that failed", $"{main.ListTitle} {main.Rows.Count}");

        // ---- Mail that arrives while the window is open ----------------------------------------------------------------
        await Browse("");
        int before = Shown().Count, mail = (await List(ListScope.Latest)).Count, routeCount = byId[route.Id!].Count;
        suite.Equal(Lined(folders).Count(), before, "every subject is in the sidebar before more mail arrives");
        // An answer from a calendar in another language. What it carries says that it is one.
        await w.DeliverAsync(Mail.Tom, Mail.Sam, "Abgelehnt: " + StandUp, "<p>Tom has declined.</p>", calendar: ("REPLY",
            $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Another calendar//DE\r\nMETHOD:REPLY\r\nBEGIN:VEVENT\r\nUID:elsewhere@checks.example\r\nDTSTAMP:20260318T080000Z\r\nDTSTART:20260320T080000Z\r\nATTENDEE;PARTSTAT=DECLINED:mailto:{Mail.Tom}\r\nEND:VEVENT\r\nEND:VCALENDAR"));
        await w.DeliverAsync(Mail.Tom, Mail.Sam, "", "<p>The file we spoke about.</p>");
        await w.DeliverAsync(Mail.Tom, Mail.Sam, "RE:", "<p>And one more thing.</p>");
        await World.SettleAsync(600);
        var now = await List(ListScope.Latest); var arrived = now.Take(3).ToList();
        suite.Check(now.Count == mail + 3 && arrived.All(r => r.SubjectId.Length == 0) && arrived[2].Header.Kind == ItemKind.MeetingResponse && Shown().Count == before && !Shown().Any(f => f.Name.Contains(StandUp, StringComparison.Ordinal) || f.Name.Trim().Length == 0),
            "an answer from another calendar and two emails without a subject arrive in Latest mail and add nothing to the sidebar", $"{Shown().Count} of {before}: {string.Join(" / ", arrived.Select(r => r.Header.Subject + "=" + r.SubjectName))}");
        await w.DeliverAsync(Mail.Tom, Mail.Sam, "Accepted offer for the venue", "<p>They took our offer.</p>");
        await World.UntilAsync(() => Shown().Count == before + 1, "the new subject", 20);
        suite.Equal("Accepted offer for the venue 1", $"{Shown()[0].Name} {Shown()[0].Count}", "mail that only begins with the word gets its folder, at the top of latest activity");
        await w.DeliverAsync(Mail.Marcus, Mail.Sam, "Automatic reply: " + Mail.Route, "<p>I am away until Monday.</p>");
        await World.UntilAsync(() => Shown().FirstOrDefault(f => f.Id == route.Id)?.Count == routeCount + 1, "the automatic reply in its subject", 20);
        suite.Check(Shown().Count == before + 1 && Shown()[0].Id == route.Id && !Shown().Any(f => f.Name.StartsWith("Automatic", StringComparison.Ordinal)), "an automatic reply is counted in the subject it answers and makes no folder of its own", string.Join(" / ", Shown().Take(2).Select(f => $"{f.Name} {f.Count}")));

        // ---- The same in the dark theme, for the eye ---------------------------------------------------------------------
        await main.NavigateAsync(new Place(ListScope.Latest)); await main.OpenAsync(main.Row(h => h.Key == invite.Key, "the stand-up invitation"));
        w.Desk.Pref.Theme = "Dark"; w.Desk.Pref.DarkMessages = true; w.Desk.Restyle(); await World.SettleAsync(400);
        await World.ShotAsync(main, Shot("subjects-invitation-dark"));
        main.Width = 960; await World.SettleAsync(400);
        suite.Check(Shown().Count == before + 1 && main.Reader.Row?.Key == invite.Key, "the list of subjects is the same at 960 wide and in the dark theme");
        await World.ShotAsync(main, Shot("subjects-invitation-960-dark"));
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}
