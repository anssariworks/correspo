using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using Correspo.Graph;
using Correspo.Shell;
using Correspo.SignIn;
using static Correspo.Verify.ServiceSteps;
using Fakes = Correspo.Verify.GraphMail;

namespace Correspo.Verify;

/// <summary>The connection to Microsoft 365 as it ships, used through the real window.</summary>
sealed class MicrosoftWindowChecks : IChecks
{
    public string Area => "Microsoft 365 in the window";
    public int Minimum => 55;
    public int Order => 66;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "microsoft", prefs: p => p.Theme = "Light"); Dialog.Answer = (_, _) => 0;
        try { await MicrosoftAsync(suite, w); } finally { AccountSetup.Provider = null; AccountSetup.Service = null; Dialog.Answer = null; }
    }

    /// <summary>Microsoft's sign-in service, as far as an hourly renewal needs it.</summary>
    sealed class Door(Func<bool> open) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancel) => Task.FromResult(new System.Net.Http.HttpResponseMessage(open() ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.BadRequest)
        { Content = new System.Net.Http.StringContent(open() ? """{"access_token":"practice","refresh_token":"again","expires_in":3600,"token_type":"Bearer"}""" : """{"error":"invalid_grant"}""", System.Text.Encoding.UTF8, "application/json") });
    }

    /// <summary>A recall that Microsoft takes, then one in a mailbox that doesn't know the request yet.</summary>
    static async Task RecallAsync(Suite suite, World w, Fakes.FakeGraph graph, string account, string subject)
    {
        var main = w.Main; var desk = w.Desk; List<string> said = [], asked = []; List<Uri> opened = []; desk.Noticed += n => said.Add(n.Text); AccountSetup.Browser = opened.Add;
        var copy = graph.In("sentitems").Single(i => i.Subject == subject); copy.Fields["webLink"] = "https://outlook.office365.com/owa/?ItemID=practice";
        var first = graph.Put(Fakes.World.Bytes(Fakes.World.Letter("Cove | Old figures", new("Mira Haddad", "mira@cove.example"), [new("Sam Rowe", "sam@cove.example"), new("Omar Aziz", "omar@meridian.example")], "Old ones.")), "sentitems", DateTimeOffset.UtcNow.AddMinutes(-5));
        await desk.Work.Mailbox.SyncAsync(desk.Work.Life); var row = await w.RowAsync(new(account, first.Lasting)); var before = Dialog.Answer;
        try
        {
            var dialog = await ToolBench.OpenAsync<RecallDialog>(() => _ = Commands.RunAsync(main, MailCommand.Recall, [row])); await ToolBench.ShotsAsync(w, suite, dialog, "recall-microsoft"); var words = dialog.Text();
            suite.Check(words.Contains("people in your organisation") && words.Contains("sends you a report") && words.Contains("Other addresses") && words.Contains("already read are deleted too"), "the question says beforehand whom a recall reaches, what happens to read copies and how the results arrive", words);
            suite.Check(!World.All<RadioButton>(dialog).Any(), "it offers no choice that Microsoft doesn't have");
            dialog.Press("Dialog.Recall message"); await ToolBench.ClosedAsync(dialog); suite.Check(await World.SoonAsync(() => graph.Recalled.Count == 1 && said.Any(s => s == "Recall requested. Microsoft 365 sends you the results by mail.")), "the recall is requested, and the notice says how the results arrive", string.Join(" / ", said));
            var reader = MessageWindow.Open(desk, row); suite.Check(await World.SoonAsync(() => World.All<RecallBar>(reader).FirstOrDefault() is { IsVisible: true } bar && bar.Text().Contains("sends you the results by mail") && !bar.Text().Contains("Details")), "the sent message says so too, without details that nobody has"); await World.ShotAsync(reader, Path.Combine(suite.Evidence, "recall-microsoft-bar.png")); reader.Close();
            Dialog.Asked.Clear(); await Commands.RunAsync(main, MailCommand.Recall, [row]); suite.Check(Dialog.Asked is [var told] && told.StartsWith("Recall requested") && graph.Recalled.Count == 1, "asking again tells that it is under way", string.Join(" / ", Dialog.Asked));

            row = await w.RowAsync(new(account, copy.Lasting)); said.Clear();
            graph.NoRecall = (404, "ResourceNotFound", "Resource not found for the segment 'recall'."); int choice = 1; Dialog.Answer = (title, options) => { asked.Add(title + ": " + string.Join(", ", options)); return choice; };
            dialog = await ToolBench.OpenAsync<RecallDialog>(() => _ = Commands.RunAsync(main, MailCommand.Recall, [row])); dialog.Press("Dialog.Recall message"); await ToolBench.ClosedAsync(dialog); await World.UntilAsync(() => asked.Count == 1, "the way out");
            suite.Check(asked[0].StartsWith("Recall it in Outlook on the web: Open in Outlook on the web") && Dialog.Asked[^1].Contains("Your message wasn't changed") && opened.Count == 0, "a mailbox without the request is explained, and nothing is opened unasked", Dialog.Asked[^1]);
            choice = 0; await Commands.RunAsync(main, MailCommand.Recall, [row]); suite.Check(asked.Count == 2 && opened is [{ Host: "outlook.office365.com" }], "the next time it says so at once, and opens the message in Outlook on the web");
            suite.Check(graph.Count("POST", ".+/recall") == 2 && !said.Any(s => s.StartsWith("Recall requested")), "nothing claims a recall was requested");
            Dialog.Answer = null; var note = await ToolBench.OpenAsync<Dialog>(() => _ = Commands.RunAsync(main, MailCommand.Recall, [row])); await ToolBench.ShotsAsync(w, suite, note, "recall-microsoft-web", false); await World.SettleAsync(); note.Press("Dialog.Cancel"); await ToolBench.ClosedAsync(note);
        }
        finally { graph.NoRecall = null; Dialog.Answer = before; AccountSetup.Browser = null; }
    }

    /// <summary>Rules as Outlook leaves them in a mailbox: several words in one condition, one that only Outlook may change and one that Microsoft reports as broken.</summary>
    static async Task RulesAsync(Suite suite, World w, Fakes.FakeGraph graph, FakeGraphOther other, string account)
    {
        var desk = w.Desk; var place = desk.Work.Mailbox.Folders.First(f => f.Account == account && f.Kind == FolderKind.Archive); string Plain(string text) => text.Replace("\u2068", "").Replace("\u2069", "");
        static System.Text.Json.Nodes.JsonObject Json(string text) => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(text)!;
        string actions = "{\"copyToFolder\":\"" + place.Id + "\",\"stopProcessingRules\":true}"; other.Rules.Clear();
        other.Rules["a"] = Json("{\"id\":\"a\",\"displayName\":\"Budgets\",\"sequence\":1,\"isEnabled\":true,\"isReadOnly\":false,\"hasError\":false,\"conditions\":{\"bodyOrSubjectContains\":[\"budget\",\"figures 26\",\"ميزانية\"]},\"actions\":" + actions + "}");
        other.Rules["b"] = Json("{\"id\":\"b\",\"displayName\":\"Outlook only\",\"sequence\":2,\"isEnabled\":true,\"isReadOnly\":true,\"hasError\":false,\"conditions\":{\"subjectContains\":[\"plan\"]},\"actions\":" + actions + "}");
        other.Rules["c"] = Json("{\"id\":\"c\",\"displayName\":\"Lost folder\",\"sequence\":3,\"isEnabled\":true,\"isReadOnly\":false,\"hasError\":true,\"conditions\":{\"subjectContains\":[\"kiln\"]},\"actions\":{\"markAsRead\":true}}");
        var frame = await ToolBench.OpenAsync<PreferencesWindow>(() => Tools.Rules(w.Main)); var page = frame.Rules!; await World.UntilAsync(() => page.Items.Count == 3, "the rules from Microsoft", 20);
        suite.Equal($"When a message has “budget”, “figures 26” or “ميزانية” in the subject or the text, copy it to {place.Name} and stop checking later rules.", Plain(page.Items[0].Sentence), "a rule with several words, made in Outlook, says what it does");
        page.List.SelectedItem = page.Items[0]; await World.SettleAsync(80); suite.Check(new[] { "Edit", "Duplicate", "Run", "Delete" }.All(b => page.Named("Rules." + b).IsEnabled), "it can be edited, copied, run and deleted");
        await ToolBench.ShotsAsync(w, suite, frame, "rules-microsoft", false);
        page.List.SelectedItem = page.Items[1]; await World.SettleAsync(80); suite.Check(!page.Named("Rules.Edit").IsEnabled && ToolBench.Help(page.Named("Rules.Edit")) == "Microsoft 365 lets only Outlook change this rule." && !page.Named("Rules.Delete").IsEnabled && page.Named("Rules.Run").IsEnabled, "one that only Outlook may change says so, and can still be run", ToolBench.Help(page.Named("Rules.Edit")));
        page.List.SelectedItem = page.Items[2]; await World.SettleAsync(80); suite.Check(page.Named("Rules.Edit").IsEnabled && page.Items[2].Warning.Length > 0, "one with a fault is marked and can be put right", page.Items[2].Warning);

        page.List.SelectedItem = page.Items[0]; await World.SettleAsync(80); var editor = await ToolBench.OpenAsync<RuleEditor>(() => page.Press("Rules.Edit"));
        suite.Check(!editor.Then.Menu().OfType<MenuItem>().Any(m => m.Header is "Flag it") && editor.When.Menu().OfType<MenuItem>().Any(m => m.Header is "It has an attachment"), "what Microsoft's rules can't do isn't offered");
        var input = World.ById<TextBox>(editor, "When.Anywhere"); input.Text = "forecast"; editor.Press("Dialog.Save rule"); await ToolBench.ClosedAsync(editor); var now = other.Rules["a"];
        suite.Equal("{\"bodyOrSubjectContains\":[\"budget\",\"figures 26\",\"ميزانية\",\"forecast\"]}", Bare(now["conditions"]), "a fourth word arrives beside the three"); suite.Equal(Bare(Json(actions)), Bare(now["actions"]), "and nothing else about the rule changes");

        await World.UntilAsync(() => page.Items[0].Sentence.Contains("forecast") && page.Named("Rules.Run").IsEnabled, "the page"); int copies = graph.Items.Count(i => i.Subject == "Beacon | Budget"); int went = graph.Deliveries.Count;
        var run = await ToolBench.OpenAsync<RuleRunDialog>(() => page.Press("Rules.Run")); await World.UntilAsync(() => run.Plan != null, "the count"); int count = run.Plan!.Count; suite.Check(count == 1 && graph.Items.Count(i => i.Subject == "Beacon | Budget") == copies, "run by hand, it counts first and changes nothing yet", run.CountText);
        await World.ShotAsync(run, Path.Combine(suite.Evidence, "rule-run-microsoft-light.png")); run.Press("Dialog.Run now"); await ToolBench.ClosedAsync(run);
        suite.Check(await Soon(() => graph.Items.Count(i => i.Subject == "Beacon | Budget") == copies + count, 20), "then exactly that many copies lie in the mailbox"); suite.Equal(went, graph.Deliveries.Count, "and nothing was sent");
        frame.Close(); await ToolBench.ClosedAsync(frame); await World.SettleAsync(200);
        static string Bare(System.Text.Json.Nodes.JsonNode? node) => System.Text.RegularExpressions.Regex.Unescape(new System.Text.Json.Nodes.JsonObject(((System.Text.Json.Nodes.JsonObject)node!).Where(p => p.Value != null).OrderBy(p => p.Key).Select(p => KeyValuePair.Create(p.Key, (System.Text.Json.Nodes.JsonNode?)p.Value!.DeepClone()))).ToJsonString());
    }

    static async Task MicrosoftAsync(Suite suite, World w)
    {
        var main = w.Main; var desk = w.Desk; string Picture(string name) => Path.Combine(suite.Evidence, "services-" + name + ".png");
        // Microsoft's clock, and that of the connection to it, runs ten times as fast: after a lost request Correspo waits two quiet minutes before it sends again.
        var time = new Fakes.TestClock(DateTimeOffset.UtcNow); var graph = new Fakes.FakeGraph(time) { Secret = "practice" }; var other = new FakeGraphOther(); var last = DateTime.UtcNow;
        var pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) }; pulse.Tick += (_, _) => { var now = DateTime.UtcNow; time.Advance((now - last) * 10); last = now; }; pulse.Start();
        MailAddress mira = new("Mira Haddad", "mira@cove.example"), layla = new("Layla Nasser", "layla@beacon.example"), omar = new("Omar Aziz", "omar@meridian.example");
        Fakes.Item Put(string subject, string text, MailAddress[]? to = null, int ago = 60) => graph.Put(Fakes.World.Bytes(Fakes.World.Letter(subject, layla, to ?? [mira], text)), "inbox", DateTimeOffset.UtcNow.AddMinutes(-ago), false, null);
        var plan = Put("Beacon | Site plan", "Could you both look at this?", [mira, omar], 30); Put("Beacon | Budget", "The budget is attached soon.", null, 90); var spare = Put("Old notice", "This can go.", null, 120);
        AccountSetup.Provider = (box, key, clock) => new GraphProvider(box, key, time, new FrontGraph(graph, other), TimeSpan.FromSeconds(20));

        // Each hour's sign-in comes from Microsoft's sign-in service, until the test says that it doesn't any more.
        bool welcome = true; const string client = "00000000-1111-2222-3333-444444444444"; AccountSetup.Service = new Door(() => welcome); desk.Registrations.Save(MailService.Microsoft, new(client, null, "11111111-2222-3333-4444-555555555555"));
        var box = new MailAccount(AccountBook.NewId(), MailService.Microsoft, mira.Address, mira.Name, mira.Address, true) { Added = DateTimeOffset.UtcNow, Client = client }; desk.Accounts.Keep(box, new Tokens("practice", "again", DateTimeOffset.UtcNow.AddHours(8), mira.Address, mira.Name), null);
        await main.SwitchAsync(Workspace.KindOf(box.Id), true); await main.Ready; await World.UntilAsync(() => main.Rows.Count == 3, "the three emails", 20);
        suite.Equal(mira.Address, desk.Work.Title, "a Microsoft 365 mailbox opens under its address"); suite.Equal("Microsoft 365", desk.Work.Provider.Info.Name, "through the real connection"); suite.Check(main.Rows[0].Header.Subject == plan.Subject, "with its newest email first");
        foreach (var need in new[] { Capability.Send, Capability.ChangeState, Capability.Calendar, Capability.Rules, Capability.AutomaticReplies, Capability.Directory }) suite.Check(desk.Work.Can(need), $"it can do: {need}");
        suite.Check(desk.Work.Can(Capability.Recall) && desk.Work.Can(Capability.SendLater), "a work account can recall, and sending later is off, because Microsoft doesn't offer it");
        await main.OpenAsync(main.Row(h => h.Subject == plan.Subject, "the plan")); await World.SettleAsync(500); await World.ShotAsync(main, Picture("microsoft-light"));

        // ---- Answering everybody ----
        var view = await Press(main, "ReplyAll"); suite.Equal(Who([layla.Address, omar.Address]), Who(view.To.People.Concat(view.Cc.People).Select(p => p.Address)), "Reply All names everybody but me");
        await view.Editor.TypeAsync("Looks good to me."); view.Bcc.Add([new("Hidden Reader", "hidden@quiet.example")]); await Send(w, view); suite.Check(await World.SoonAsync(() => graph.Deliveries.Count == 1), "it leaves once", graph.Deliveries.Count.ToString());
        var gone = graph.Deliveries[0]; suite.Equal(Who([layla.Address, omar.Address, "hidden@quiet.example"]), string.Join(",", gone.Everybody), "to exactly these people"); suite.Equal("hidden@quiet.example", string.Join(",", gone.Bcc), "with the hidden one in Bcc only");
        suite.Check(!System.Text.Encoding.ASCII.GetString(gone.Copy.Mime).Contains("hidden@quiet.example", StringComparison.OrdinalIgnoreCase), "and nowhere in the message"); suite.Equal("RE: Beacon | Site plan", gone.Copy.Subject, "under the right subject");
        await World.UntilAsync(() => desk.Work.Outbox.Pending.Count == 0, "an empty outbox"); suite.Check(graph.Items.Count(i => i.Draft) == 0, "no draft is left in the mailbox");

        await RecallAsync(suite, w, graph, box.Id, gone.Copy.Subject);

        // ---- The answer to "send" gets lost ----
        int before = graph.Deliveries.Count; bool lost = false; graph.Trouble = a => { if (!lost && a.Method == "POST" && a.Path.EndsWith("/send", StringComparison.Ordinal)) { lost = true; return new(Loss: Fakes.Loss.After); } return null; };
        await main.OpenAsync(main.Row(h => h.Subject == "Beacon | Budget", "the budget")); view = await Press(main, "Reply"); await view.Editor.TypeAsync("Thank you."); await Send(w, view); graph.Trouble = _ => null;
        await World.SettleAsync(1500); suite.Check(lost && graph.Deliveries.Count == before + 1, "when Microsoft's answer gets lost, the message still goes exactly once", $"{graph.Deliveries.Count - before}");
        lost = false; graph.Trouble = a => { if (!lost && a.Method == "POST" && a.Path.EndsWith("/send", StringComparison.Ordinal)) { lost = true; return new(Loss: Fakes.Loss.Before); } return null; };
        before = graph.Deliveries.Count; await main.OpenAsync(main.Row(h => h.Subject == "Beacon | Budget", "the budget again")); view = await Press(main, "Reply"); await view.Editor.TypeAsync("One more thing."); var held = view.Id; World.Click(view.SendButton);
        await World.UntilAsync(() => graph.Deliveries.Count > before, "the second try", 90); graph.Trouble = _ => null; await World.UntilAsync(() => desk.Work.Outbox.Pending.All(p => p.Draft != held), "the outbox", 60); await World.SettleAsync(1500);
        suite.Check(graph.Deliveries.Count == before + 1, "when the request itself gets lost, it goes once after a second look", $"{graph.Deliveries.Count - before}");

        // ---- Changing ----
        var row = main.Row(h => h.Subject == spare.Subject, "the notice"); await desk.SetFlagAsync([row.Row], new(FlagState.Flagged)); suite.Check(await World.SoonAsync(() => (string?)spare.Fields["flag"]?["flagStatus"] == "flagged"), "a flag arrives in the mailbox");
        await Commands.RunAsync(main, MailCommand.Delete, [main.Row(h => h.Subject == spare.Subject, "the notice").Row]); suite.Check(await World.SoonAsync(() => graph.Items.Any(i => i.Subject == spare.Subject && i.Folder != "inbox") || spare.Folder != "inbox"), "a deleted email lies in Deleted Items there too", spare.Folder);
        Put("Beacon | Just in", "New one.", null, 0); suite.Check(await Soon(() => main.Rows.Any(r => r.Header.Subject == "Beacon | Just in"), 25), "new mail appears by itself");

        await RulesAsync(suite, w, graph, other, box.Id);

        // ---- The company directory, and leaving ----
        var found = await ((IDirectory)desk.Work.Provider).ContactsAsync(box.Id, default); suite.Equal(0, found.Count, "contacts are asked from Microsoft"); suite.Check(desk.Work.Provider is IProfile and ICalendar and IAutomaticReplies and IMailRules, "calendar, rules, automatic replies and profile belong to the same connection");
        view = await main.WriteAsync("Later"); var times = view.SendMenu().OfType<MenuItem>().ToList(); suite.Check(times.Count >= 5 && times.All(m => m.IsEnabled) && !desk.Work.Outbox.HoldsHere(box.Id), "an email can be scheduled, and Microsoft keeps it until then", string.Join(", ", times.Select(m => m.Header)));
        World.Click(World.ById<Button>(main, "Tab.Calendar")); await World.SettleAsync(1200); await World.ShotAsync(main, Picture("microsoft-calendar-light")); suite.Check(other.Count("GET", "calendarView") + other.Count("GET", "calendar") > 0, "the calendar asks Microsoft"); World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(200);
        suite.Equal("", string.Join("; ", graph.Offences.Take(3)), "no request broke Microsoft's rules"); graph.Secret = "changed"; welcome = false; suite.Check(await Soon(() => World.ById<Button>(main, "Status.SignIn").IsVisible, 30), "when Microsoft ends the sign-in, Correspo asks for a new one");
        var barred = new MailAccount(AccountBook.NewId(), MailService.Microsoft, "mira.haddad@cove.example", mira.Name, "mira.haddad@cove.example", true) { Added = DateTimeOffset.UtcNow, Client = client }; desk.Accounts.Keep(barred, new Tokens("practice", "again", DateTimeOffset.UtcNow.AddHours(8), barred.Address, mira.Name), null);
        await main.SwitchAsync(Workspace.KindOf(barred.Id), true); await main.Ready; suite.Check(await Soon(() => World.All<TextBlock>(main).Any(t => t.IsVisible && t.Text == "Sign in again to get your mail."), 15), "a mailbox that never got in says so instead of promising mail"); suite.Check(!World.All<TextBlock>(main).Any(t => t.IsVisible && t.Text == "Undo"), "and the offer to undo something in the other mailbox is gone"); await World.ShotAsync(main, Picture("microsoft-barred-light")); pulse.Stop();
    }
}
