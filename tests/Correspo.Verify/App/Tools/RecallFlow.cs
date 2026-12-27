using System.Windows.Controls;
using Correspo.Shell;
using static Correspo.Verify.ToolBench;

namespace Correspo.Verify;

/// <summary>Recalls through the dialog and the bar, judged by what the recipients' mailboxes hold afterwards.</summary>
sealed class RecallFlow : IChecks
{
    public string Area => "Tools recall";
    public int Minimum => 37;
    public TimeSpan Limit => TimeSpan.FromMinutes(6);

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "recall", prefs: p => p.Theme = "Light");
        var main = w.Main; var service = (IRecall)w.Desk.Work.Provider; var said = new List<string>(); w.Desk.Noticed += n => said.Add(n.Text);
        string Bar(MessageWindow window) => World.All<RecallBar>(window).FirstOrDefault() is { IsVisible: true } bar ? bar.Text().Split('\n').First(t => t.StartsWith("Recall")) : "";
        Task<RecallDialog> Ask(MessageRow row) => OpenAsync<RecallDialog>(() => _ = Commands.RunAsync(main, MailCommand.Recall, [row]));

        // A partly successful recall: two unread copies, one read copy, one person outside.
        const string first = "Harbour Logistics | Draft figures";
        var key = await w.SendAsync(Sam, $"{Tom},{Priya}", first, "These are the draft figures.", $"{Nadia},{Dana}");
        await w.MarkReadAsync(Priya, first);
        var row = await w.RowAsync(key);
        var reader = MessageWindow.Open(w.Desk, row); await World.UntilAsync(() => reader.Reader.Row?.Key == key && reader.Reader.Bars.Children.Count > 0, "the sent message"); await World.SettleAsync();
        suite.Equal("", Bar(reader), "A sent message nobody recalled shows no recall bar");
        var dialog = await Ask(row);
        string inside = World.ById<TextBlock>(dialog, "Recall.Inside").Text, outside = World.ById<TextBlock>(dialog, "Recall.Outside").Text;
        suite.Equal(first, World.ById<TextBlock>(dialog, "Recall.Subject").Text, "The question names the subject");
        suite.Check(new[] { "Tom", "Priya", "Nadia" }.All(inside.Contains) && !inside.Contains("Dana"), "The question lists the people inside the organisation", inside);
        suite.Equal("Dana Whitfield", outside, "The question lists the people outside separately");
        suite.Check(!dialog.DeleteRead && dialog.Text().Contains("can't take back copies that were forwarded"), "It starts with unread copies only and says what a recall can't do");
        await ShotsAsync(w, suite, dialog, "recall-ask");
        dialog.Press("Dialog.Cancel"); await ClosedAsync(dialog);
        suite.Check(await service.RecallStatusAsync(key, default) == null && w.Held(Tom, first).Count == 1, "Cancelling the question requests nothing");

        dialog = await Ask(row); dialog.Press("Dialog.Recall message"); await ClosedAsync(dialog);
        await World.UntilAsync(() => Bar(reader).Length > 0, "the recall bar");
        suite.Equal("Recall: 3 waiting, 1 outside your organisation", Bar(reader), "The bar appears on the open message while the recall is pending");
        suite.Check(said.Any(s => s.StartsWith("Recall requested for 3 people")), "The notice says it was requested, not that it worked", string.Join(" / ", said));
        suite.Check(w.Held(Tom, first).Count == 1, "Nothing is removed before the service acts");
        await w.Service.AdvanceAsync();
        await World.UntilAsync(() => !Bar(reader).Contains("waiting"), "the recall result");
        suite.Equal("Recall: 2 recalled, 1 already read, 1 outside your organisation", Bar(reader), "The bar updates by itself with the totals");
        suite.Check(w.Held(Tom, first).Count == 0 && w.Held(Nadia, first).Count == 0, "The unread copies are gone from the recipients' mailboxes");
        suite.Equal(1, w.Held(Priya, first).Count, "The copy that had been read stays");
        suite.Equal(1, w.Held(Dana, first).Count, "The copy outside the organisation stays");
        await World.ShotAsync(reader, Path.Combine(suite.Evidence, "recall-bar-light.png"));
        {
            var strip = World.ById<Border>(reader, "Recall.Bar"); var pane = reader.Reader; double left = strip.TranslatePoint(new(), pane).X, edge = World.ById<TextBlock>(pane, "Reader.Subject").TranslatePoint(new(), pane).X;
            suite.Check(Math.Abs(left - edge) < .5 && Math.Abs(pane.ActualWidth - left - strip.ActualWidth - Metric.ReaderSide) < .5, "The recall bar starts where the subject starts and ends where the header ends, like every other bar", $"{left:0.#} to {left + strip.ActualWidth:0.#}, subject at {edge:0.#}, pane {pane.ActualWidth:0.#}");
        }

        var details = await OpenAsync<RecallDetails>(() => reader.Press("Bar.Details"));
        var lines = World.All<Border>(details).Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Recall.Recipient").Select(System.Windows.Automation.AutomationProperties.GetName).ToList();
        suite.Check(lines.Count == 4 && lines.Any(l => l.Contains("tom.ellery") && l.Contains("Recalled")) && lines.Any(l => l.Contains("priya.raman") && l.Contains("Already read")) && lines.Any(l => l.Contains("dana.whitfield") && l.Contains("Not recalled")), "The details give each person's own result", string.Join(" / ", lines));
        await ShotsAsync(w, suite, details, "recall-details");
        details.Press("Dialog.Close"); await ClosedAsync(details);
        details = await OpenAsync<RecallDetails>(() => _ = Commands.RunAsync(main, MailCommand.Recall, [row]));
        suite.Check(details.SummaryText.StartsWith("Recall: 2 recalled"), "Asking again shows how the first recall went", details.SummaryText);
        details.Press("Dialog.Close"); await ClosedAsync(details); reader.Close();

        // Read copies as well, a mailbox that can't be reached, and a group.
        const string second = "Harbour Logistics | Wrong attachment";
        key = await w.SendAsync(Sam, Team, second, "Wrong file, sorry."); await w.MarkReadAsync(Priya, second); row = await w.RowAsync(key);
        int holders = w.Service.AccountIds.Count(a => a != Sam && w.Held(a, second).Count > 0);
        w.Service.Faults.DenyMailbox(Tom);
        reader = MessageWindow.Open(w.Desk, row); await World.UntilAsync(() => reader.Reader.Row?.Key == key, "the group message");
        dialog = await Ask(row); inside = World.ById<TextBlock>(dialog, "Recall.Inside").Text;
        suite.Check(inside.Contains("Tom") && inside.Contains("Priya") && !World.All<TextBlock>(dialog).Any(t => System.Windows.Automation.AutomationProperties.GetAutomationId(t) == "Recall.Outside"), "A group is opened up into its members", inside);
        Choose(World.ById<RadioButton>(dialog, "Recall.All")); suite.Check(dialog.DeleteRead, "Read copies can be included");
        dialog.Press("Dialog.Recall message"); await ClosedAsync(dialog);
        await w.PassAsync(TimeSpan.FromMinutes(5));
        await World.UntilAsync(() => Bar(reader).Contains("1 waiting"), "the partial result");
        suite.Check(w.Held(Priya, second).Count == 0, "With read copies included, a read copy is removed as well");
        suite.Equal(1, w.Held(Tom, second).Count, "A mailbox that can't be reached keeps its copy");
        suite.Check(Bar(reader).StartsWith("Recall: 1 waiting, ") && Bar(reader).Contains(" recalled") && holders > 2, "The bar keeps waiting for the unreachable mailbox", Bar(reader));
        w.Service.Faults.Clear(); await w.PassAsync(TimeSpan.FromMinutes(5));
        await World.UntilAsync(() => !Bar(reader).Contains("waiting"), "the last answer");
        suite.Check(w.Held(Tom, second).Count == 0 && !Bar(reader).Contains("failed"), "When the mailbox can be reached again the recall finishes", Bar(reader));
        reader.Close();

        const string third = "Harbour Logistics | Old price list";
        key = await w.SendAsync(Sam, $"{Tom},{Priya}", third); row = await w.RowAsync(key);
        w.Service.Faults.DenyMailbox(Tom); dialog = await Ask(row); dialog.Press("Dialog.Recall message"); await ClosedAsync(dialog);
        await w.Service.AdvanceAsync(); await w.PassAsync(TimeSpan.FromHours(25));
        details = await OpenAsync<RecallDetails>(() => _ = Commands.RunAsync(main, MailCommand.Recall, [row]));
        suite.Equal("Recall: 1 recalled, 1 failed", details.SummaryText, "A recall that can't reach a mailbox for a day is reported as failed");
        suite.Check(details.Text().Contains("couldn't be reached for 24 hours") && w.Held(Tom, third).Count == 1, "The reason is shown and the copy really is still there");
        details.Press("Dialog.Close"); await ClosedAsync(details); w.Service.Faults.Clear();

        // Messages that can't be recalled are explained and nothing is requested.
        async Task Refused(MessageRow r, string words, string id)
        {
            Dialog.Answer = (_, _) => 0; Dialog.Asked.Clear(); said.Clear();
            await Commands.RunAsync(main, MailCommand.Recall, [r]); Dialog.Answer = null;
            string told = string.Join(" ", Dialog.Asked.Concat(said));
            suite.Check(told.Contains(words) && (!r.Header.Outgoing || await service.RecallStatusAsync(r.Key, default) == null), id, told);
        }
        await Refused(await w.RowAsync(await w.SendAsync(Sam, Dana, "Cove Energy | Cover note")), "Nobody in your organisation received this message", "Mail sent only outside is explained");
        string later = "Harbour Logistics | Later";
        key = await w.SendAsync(Sam, Tom, later, defer: w.Desk.Work.Now.AddHours(3));
        await Refused(await w.RowAsync(key), "Cancel the delayed send instead", "A delayed message points to cancelling the send, not to a recall");
        suite.Check(w.Service.Inspect(Sam).Any(i => i.Key == key && i.Folder.Kind == FolderKind.Outbox), "The delayed message is still waiting in the Outbox");
        const string mine = "Harbour Logistics | From Tom"; await w.SendAsync(Tom, Sam, mine);
        var received = await w.RowAsync(w.Held(Sam, mine).Single().Key);
        await Refused(received, "Only messages you sent can be recalled", "A received message can't be recalled");
        suite.Check(Recall.BarFor(w.Desk, received) == null, "A received message never gets a recall bar");

        w.Service.Faults.ReadOnly = true;
        key = await SentReadOnlyAsync(w);
        await Refused(await w.RowAsync(key), "This practice mailbox is read-only at the moment.", "A read-only mailbox refuses with its own sentence");
        w.Service.Faults.ReadOnly = false;
        suite.Check(World.Unhandled.Count == 0, "No unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
    static async Task<MessageKey> SentReadOnlyAsync(World w)
    {
        w.Service.Faults.ReadOnly = false;
        try { return await w.SendAsync(Sam, Tom, "Harbour Logistics | Last one"); } finally { w.Service.Faults.ReadOnly = true; }
    }
}
