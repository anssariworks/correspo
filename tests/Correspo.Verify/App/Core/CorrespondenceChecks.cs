using System.Text;
using System.Windows.Controls;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Scenario 8: who a reply reaches, from which address, and what travels with it. Always read from the recipients' own mailboxes.</summary>
sealed class RecipientChecks : IChecks
{
    public string Area => "Recipients";
    public int Minimum => 29;
    public int Order => 14;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "people"); var main = w.Main; await w.IndexedAsync();
        var answers = new Queue<int>(); Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answers.Count > 0 ? answers.Dequeue() : throw new InvalidOperationException("An unexpected question: " + Dialog.Asked[^1]);
        try { await Run(suite, w, main, answers); } finally { Dialog.Answer = null; }
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
    static string Who(RecipientBox box) => string.Join(",", box.People.Select(p => p.Address).Order());
    static async Task<ComposeView> Press(MainWindow main, string button) { var before = main.Compose; World.Click(World.ById<Button>(main.Reader, "Reader." + button)); return await main.ComposerAsync(before); }
    static async Task Leave(MainWindow main) { World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(60); }
    static async Task Send(World w, MainWindow main, ComposeView view)
    {
        var id = view.Id; World.Click(view.SendButton);
        await World.UntilAsync(() => main.Drafts.All(d => d.Id != id), "the draft to leave", 20);
        await World.UntilAsync(() => w.Desk.Work.Outbox.Pending.All(p => p.Draft != id), "the outbox", 20);
    }

    static async Task Run(Suite suite, World w, MainWindow main, Queue<int> answers)
    {
        // The confidential comment must not have travelled on in anybody's quoted history, or the checks below would prove nothing.
        suite.Equal($"{Mail.Priya},{Mail.Sam}", string.Join(",", w.Service.AccountIds.Where(a => w.Service.Inspect(a).Any(i => { var m = Mail.Parse(i.Mime); return ((m.HtmlBody ?? "") + m.TextBody).Contains("fourth route", StringComparison.Ordinal); })).Order()), "only Priya and I hold the confidential comment");

        // The three replies to one proof differ in who was on them. Each answer follows its own source.
        await main.SubjectAsync("route 03", Mail.Route);
        var correction = main.Row(h => h.From.Address == Mail.Marcus && h.Preview.Contains("One correction", StringComparison.Ordinal), "the correction"); await main.OpenAsync(correction);
        var view = await Press(main, "ReplyAll"); var h = correction.Header;
        suite.Equal(string.Join(",", h.To.Concat(h.Cc).Append(h.From).Select(p => p.Address).Where(a => a != Mail.Sam).Distinct().Order()), string.Join(",", view.To.People.Concat(view.Cc.People).Select(p => p.Address).Order()), "Reply All to the correction reaches everyone on the correction");
        suite.Check((await view.Editor.HtmlAsync()).Contains("2026", StringComparison.Ordinal) && !(await view.Editor.HtmlAsync()).Contains("happy with route 03 as shown", StringComparison.Ordinal), "and quotes the correction, not the approval");
        suite.Equal(0, view.Draft!.Attachments.Count(a => !a.Inline), "a reply carries no files along");
        await Leave(main);

        var secret = main.Row(x => x.From.Address == Mail.Priya && x.Preview.Contains("between us", StringComparison.Ordinal), "the confidential comment"); await main.OpenAsync(secret);
        view = await Press(main, "ReplyAll");
        suite.Check(Who(view.To) == Mail.Priya && Who(view.Cc) == "", "Reply All to a comment for me alone reaches only its sender", $"{Who(view.To)} / {Who(view.Cc)}");
        // Adding a client to an internal conversation is stopped with a question.
        view.Cc.Add([new("Dana Whitfield", Mail.Dana)]); answers.Enqueue(1); int danaHolds = w.Service.Inspect(Mail.Dana).Count;
        World.Click(view.SendButton); await World.UntilAsync(() => answers.Count == 0, "the question"); await World.SettleAsync(150);
        suite.Check(Dialog.Asked[^1].Contains("only between people in your organisation", StringComparison.Ordinal) && Dialog.Asked[^1].Contains("Dana", StringComparison.Ordinal), "sending an internal comment to a client asks first", Dialog.Asked[^1]);
        suite.Check(main.Compose == view && w.Service.Inspect(Mail.Dana).Count == danaHolds && w.Desk.Work.Outbox.Pending.Count == 0, "and Keep writing sends nothing");
        view.Cc.Remove(view.Cc.People[0]); await Send(w, main, view);
        suite.Check(w.Received(Mail.Priya, "RE: " + Mail.Route).Count == 1 && w.Service.Inspect(Mail.Dana).Count == danaHolds, "without the client it goes to the colleague only");

        // Forward keeps the files, starts without recipients, and sends the originals.
        var proof = main.Row(x => x.Outgoing && x.AttachmentNames.Contains("Cove_AR26_Route03_v4.pdf"), "my version 4"); await main.OpenAsync(proof);
        view = await Press(main, "Forward");
        suite.Check(view.To.People.Count + view.Cc.People.Count == 0, "Forward starts without recipients");
        World.Click(view.SendButton); await World.UntilAsync(() => view.Bars.Tag is "blockers", "the reason"); 
        suite.Check(World.All<TextBlock>(view.Bars).Any(t => t.Text == "Add at least one recipient."), "and can't be sent like that");
        view.To.Input.Text = "nobody in particular"; World.Click(view.SendButton); await World.UntilAsync(() => World.All<TextBlock>(view.Bars).Any(t => t.Text.Contains("isn't an email address yet", StringComparison.Ordinal)), "the unresolved name");
        suite.Check(main.Compose == view, "an unresolved name stops the message too");
        view.To.Input.Text = ""; view.To.Add([new("Leen Qasim", Mail.Leen)]); await Send(w, main, view);
        var forwarded = w.Received(Mail.Leen, "FW: " + Mail.Route).Single().Mime;
        suite.Equal(Mail.Hash(await w.Desk.Work.Mailbox.AttachmentAsync(proof.Key, (await w.Desk.Work.Mailbox.ContentAsync(proof.Key, default)).Attachments.First(a => !a.Inline).Id, default)), Mail.Hash(forwarded.Attachments.Single().Bytes()), "the forwarded file is the original, byte for byte");
        suite.Equal(Mail.Leen, string.Join(",", Mail.Addresses(forwarded.To).Concat(Mail.Addresses(forwarded.Cc))), "and only the new recipient is named");
        suite.Check((forwarded.HtmlBody ?? "").Contains("data:", StringComparison.Ordinal) == false && forwarded.BodyParts.Count(p => p.ContentId != null && (forwarded.HtmlBody ?? "").Contains("cid:" + p.ContentId, StringComparison.Ordinal)) == System.Text.RegularExpressions.Regex.Matches(forwarded.HtmlBody ?? "", "cid:").Count, "pictures in the text travel with it");

        // Answering my own message goes to the people it went to.
        await main.SubjectAsync("route 03", Mail.Route); await main.OpenAsync(main.Row(x => x.Key == proof.Key, "my version 4 again")); view = await Press(main, "ReplyAll");
        suite.Equal(string.Join(",", proof.Header.To.Concat(proof.Header.Cc).Select(p => p.Address).Order()), string.Join(",", view.To.People.Concat(view.Cc.People).Select(p => p.Address).Order()), "Reply All on a sent message follows its recipients");
        suite.Equal(string.Join(",", proof.Header.To.Select(p => p.Address).Order()), Who(view.To), "with To and Cc as they were"); await Leave(main);

        // Accounts, shared mailbox and alias: the reply comes from the address that was written to.
        async Task From(string search, string subject, string expected, string recipient, string note)
        {
            await main.SubjectAsync(search, subject); await main.OpenAsync(main.Row(x => !x.Outgoing && !x.Draft, subject)); var v = await Press(main, "Reply");
            suite.Equal(expected, v.Draft!.From.Address, note); await v.Editor.TypeAsync("Thank you."); await Send(w, main, v);
            suite.Equal(expected, w.Received(recipient, "RE: " + subject).Last().Mime.From.Mailboxes.Single().Address, note + ", and arrives like that");
        }
        await From("quayside", "Quayside Arts | Request for proposal", Mail.Reports, "nina@quayside.example", "mail to the shared mailbox is answered from it");
        await From("oak", "Oak & Quill | Autumn catalogue", Mail.Freelance, "otis@oakquill.example", "mail to my other account is answered from that account");
        await w.DeliverAsync(Mail.Dana, "sam@northline.example", "Written to the alias", "<p>To your short address</p>");
        await From("alias", "Written to the alias", "sam@northline.example", Mail.Dana, "mail to an alias is answered from the alias");

        // A new message: people can't be added twice, and Bcc stays between the sender and that person.
        World.Click(main.CommandButton(MailCommand.New)); view = await main.ComposerAsync();
        view.To.Add([new("Dana Whitfield", Mail.Dana)]); view.To.Add([new("Dana", Mail.Dana.ToUpperInvariant())]); view.Cc.Add([new("Jonas Weber", Mail.Jonas)]); view.Bcc.Add([new("Tom Ellery", Mail.Tom)]);
        suite.Equal(1, view.To.People.Count, "one person is listed once, however the address is typed");
        view.SubjectBox.Text = "Blind copy"; await view.Editor.TypeAsync("Please find the report attached."); answers.Enqueue(0); int asked = Dialog.Asked.Count; await Send(w, main, view);
        suite.Check(Dialog.Asked.Count == asked + 1 && Dialog.Asked[^1].Contains("mention an attachment", StringComparison.Ordinal), "a forgotten attachment is asked about once");
        suite.Check(new[] { Mail.Dana, Mail.Jonas, Mail.Tom }.All(a => w.Received(a, "Blind copy").Count == 1), "To, Cc and Bcc each receive one copy");
        suite.Check(new[] { Mail.Dana, Mail.Jonas }.All(a => { var m = w.Received(a, "Blind copy").Single().Mime; return m.Bcc.Count == 0 && !Encoding.UTF8.GetString(w.Service.Inspect(a).Last(i => Mail.Parse(i.Mime).Subject == "Blind copy").Mime).Contains(Mail.Tom, StringComparison.OrdinalIgnoreCase); }), "and nobody else can see the Bcc");
        var kept = w.Service.Inspect(Mail.Sam).Last(i => i.Folder.Kind == FolderKind.Sent);
        suite.Equal(Mail.Tom, string.Join(",", Mail.Addresses(Mail.Parse(kept.Mime).Bcc)), "my own copy remembers it");
        suite.Equal(0, answers.Count, "no question was left out");
    }
}

/// <summary>Scenario 9: drafts through switching, closing, a power cut, discarding and more editors than are kept alive.</summary>
sealed class DraftChecks : IChecks
{
    public string Area => "Draft survival";
    public int Minimum => 26;
    public int Order => 15;

    /// <summary>What a disk holds at the moment the power goes: every file as it is, while the application still runs.</summary>
    static void Freeze(string from, string to)
    {
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(dir.Replace(from, to, StringComparison.Ordinal));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Where(f => !f.Contains(@"\web", StringComparison.OrdinalIgnoreCase)))
            try { using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var d = File.Create(file.Replace(from, to, StringComparison.Ordinal)); s.CopyTo(d); }
            catch (IOException) { } // A lock file. A power cut leaves nothing of it either.
    }

    public async Task RunAsync(Suite suite)
    {
        var folder = suite.Folder("draft-files"); var file = Path.Combine(folder, "ملاحظات الغلاف.docx"); await File.WriteAllBytesAsync(file, Enumerable.Range(0, 70_000).Select(i => (byte)(i * 7)).ToArray());
        string frozen = suite.Folder("after-power-cut"); Guid reply, forward, fresh; string before;
        var w = await World.OpenAsync(suite, "drafts");
        await using (w)
        {
            var main = w.Main; await w.IndexedAsync();
            await main.SubjectAsync("route 03", Mail.Route); var source = main.Row(h => h.From.Address == Mail.Dana, "Dana"); await main.OpenAsync(source);
            World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var a = await main.ComposerAsync(); await a.Editor.TypeAsync("First draft, a reply"); reply = a.Id;
            await main.OpenAsync(main.Rows.Last(r => r.Header.AttachmentNames.Count > 0)); World.Click(World.ById<Button>(main.Reader, "Reader.Forward")); var b = await main.ComposerAsync(a); await b.Editor.TypeAsync("Second draft, a forward"); b.To.Add([new("", Mail.Leen)]); b.Cc.Input.Text = "half an addr"; forward = b.Id;
            World.Click(main.CommandButton(MailCommand.New)); var c = await main.ComposerAsync(b); c.SubjectBox.Text = "تقرير جديد"; await c.Editor.TypeAsync("المسودة الثالثة"); await c.AttachAsync([file]); fresh = c.Id;
            suite.Equal(3, main.Drafts.Count, "three drafts are open side by side");
            World.Click(main.Drafts.First(d => d.Id == reply).Tab); await World.SettleAsync(80);
            suite.Check(main.Compose == a && (await a.Editor.HtmlAsync()).Contains("First draft", StringComparison.Ordinal), "each tab brings back its own draft");
            await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts)));
            await World.UntilAsync(() => main.Rows.Count(r => r.Header.Draft) == 3, "the Drafts list");
            suite.Equal(3, main.Rows.Count, "Drafts lists all three");
            // Still typing when the power goes. At most the last second may be missing, and nothing before it.
            World.Click(main.Drafts.First(d => d.Id == reply).Tab); await World.SettleAsync(80); await a.Editor.TypeAsync(", continued", goOn: true);
            var typed = System.Diagnostics.Stopwatch.StartNew(); before = "";
            while (!before.Contains("continued", StringComparison.Ordinal) && typed.Elapsed.TotalSeconds < 6) { await Task.Delay(25); before = (await w.Desk.Work.Drafts.GetAsync(reply, default))!.Html; }
            suite.Check(typed.Elapsed.TotalSeconds < 2.5, "typing is on disk within two and a half seconds, without any command", $"{typed.Elapsed.TotalSeconds:N2} s");
            Freeze(w.Profile, frozen);
        }

        w = await World.OpenAsync(suite, "drafts", frozen);
        await using (w)
        {
            var main = w.Main; await w.IndexedAsync(); var drafts = w.Desk.Work.Drafts;
            suite.Equal(3, main.Drafts.Count, "after a power cut all three drafts reopen");
            var a = (await drafts.GetAsync(reply, default))!; var b = (await drafts.GetAsync(forward, default))!; var c = (await drafts.GetAsync(fresh, default))!;
            suite.Equal(before, a.Html, "the reply is complete to the last word");
            suite.Check(b.To.Single().Address == Mail.Leen && b.UnresolvedCc == "half an addr" && b.Attachments.Any(x => !x.Inline), "the forward has its recipient, the half-typed one and its file");
            suite.Equal("تقرير جديد", c.Subject, "the Arabic subject survives");
            suite.Equal(Mail.Hash(await File.ReadAllBytesAsync(file)), Mail.Hash(await drafts.ReadAsync(c.Attachments.Single(), default)), "and so does the attached file, byte for byte");
            suite.Equal(0, w.Desk.Work.Outbox.Pending.Count, "nothing was sent by recovering");

            World.Click(main.Drafts.First(d => d.Id == fresh).Tab); var view = await main.ComposerAsync(); await view.Editor.TypeAsync(" مكتملة");
            World.Click(main.Drafts.First(d => d.Id == forward).Tab); var other = await main.ComposerAsync(view);
            World.Click(World.ById<Button>(other, "Compose.Discard")); await World.UntilAsync(() => main.Drafts.Count == 2, "the discarded tab to close");
            suite.Check(await drafts.GetAsync(forward, default) == null, "a discarded draft is gone");
            await w.Desk.UndoAsync(); await World.UntilAsync(() => main.Drafts.Count == 3, "Undo");
            var back = await main.ComposerAsync(); await World.UntilAsync(() => back.Id == forward && back.Ready, "the restored draft");
            suite.Check((await back.Editor.HtmlAsync()).Contains("Second draft, a forward", StringComparison.Ordinal) && back.Cc.Unresolved == "half an addr" && back.Files.Items.Count > 0, "and Undo brings all of it back");
            World.Click(World.ById<Button>(back, "Compose.Discard")); await World.UntilAsync(() => main.Drafts.Count == 2, "the second discard");
        }

        w = await World.OpenAsync(suite, "drafts", frozen);
        await using (w)
        {
            var main = w.Main; await w.IndexedAsync();
            suite.Equal(string.Join(",", new[] { reply, fresh }.Order()), string.Join(",", main.Drafts.Select(d => d.Id).Order()), "the next start reopens the two that are left, not the discarded one");
            suite.Check((await w.Desk.Work.Drafts.GetAsync(fresh, default))!.Html.Contains("مكتملة", StringComparison.Ordinal), "with the latest edit");

            // A reply opened by mistake leaves nothing behind. A changed one always stays.
            await main.SubjectAsync("route 03", Mail.Route); await main.OpenAsync(main.Row(h => h.From.Address == Mail.Dana, "Dana"));
            World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var mistake = await main.ComposerAsync(); var id = mistake.Id;
            World.Click(World.ById<Button>(mistake, "Compose.Close")); await World.UntilAsync(() => main.Drafts.All(d => d.Id != id), "the close");
            suite.Check(await w.Desk.Work.Drafts.GetAsync(id, default) == null, "an untouched reply leaves no draft");
            // Closed in the very moment it opens, before its text was read.
            await main.CloseDraftAsync(main.Drafts.First(d => d.Id == reply)); w.Desk.Say(""); main.ShowDraft(reply, true); await main.CloseDraftAsync(main.Drafts.First(d => d.Id == reply)); await World.SettleAsync(600);
            suite.Check(!World.All<TextBlock>(main).Any(t => t.IsVisible && t.Text.StartsWith("Could not open", StringComparison.Ordinal)) && await w.Desk.Work.Drafts.GetAsync(reply, default) != null, "a draft closed while it is still opening is kept, and no error is shown");
            main.ShowDraft(reply, true); await World.UntilAsync(() => main.Compose is { Ready: true } v && v.Id == reply, "the draft again");
            World.Click(main.Drafts.First(d => d.Id == reply).Tab); var kept = await main.ComposerAsync(); World.Click(World.ById<Button>(kept, "Compose.Close")); await World.UntilAsync(() => main.Drafts.All(d => d.Id != reply), "the close");
            suite.Check(await w.Desk.Work.Drafts.GetAsync(reply, default) != null, "closing a written draft keeps it");
            await w.Desk.OpenDraftAsync(reply); var again = await main.ComposerAsync();
            await World.UntilAsync(() => again.Id == reply && again.Ready, "the reopened draft"); string text = await again.Editor.HtmlAsync();
            suite.Check(text.Contains("First draft, a reply, continued", StringComparison.Ordinal), "and it opens again from Drafts, with words typed after coming back in their place", text[..Math.Min(500, text.Length)]);

            // A separate window and the main window never edit the same draft at once.
            World.Click(World.ById<Button>(again, "Compose.PopOut")); await World.UntilAsync(() => w.Desk.Windows.OfType<DraftWindow>().Any(d => d.Compose.Ready), "the separate window");
            var window = w.Desk.Windows.OfType<DraftWindow>().Single(); suite.Check(window.Draft == reply && main.Drafts.All(d => d.Id != reply), "a draft moves to its own window");
            await window.Compose.Editor.TypeAsync(" Written outside."); await w.Desk.OpenDraftAsync(reply); await World.SettleAsync(80);
            suite.Check(main.Drafts.All(d => d.Id != reply), "opening it again shows that window instead of a second editor");
            window.Close(); await World.UntilAsync(() => !w.Desk.Windows.Contains(window), "the window to close"); await World.SettleAsync(200);
            suite.Check((await w.Desk.Work.Drafts.GetAsync(reply, default))!.Html.Contains("Written outside", StringComparison.Ordinal), "closing it saves first");

            // Fields can be typed into before the body has loaded. Those words count too, even when the user leaves at once.
            var previous = main.Compose; World.Click(main.CommandButton(MailCommand.New)); await World.UntilAsync(() => main.Compose != null && main.Compose != previous && main.Compose.Draft != null, "the empty composer");
            var early = main.Compose!; bool body = early.Ready; early.SubjectBox.Text = "Typed before the body was there"; early.To.Input.Text = Mail.Dana; var quick = early.Id;
            World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(900); var kept2 = await w.Desk.Work.Drafts.GetAsync(quick, default);
            suite.Check(!body, "the body was still loading when I typed");
            suite.Check(kept2?.Subject == "Typed before the body was there" && (kept2.UnresolvedTo == Mail.Dana || kept2.To.Any(p => p.Address == Mail.Dana)), "words typed before the body has loaded are saved", kept2?.Subject);

            // More drafts than live editors.
            var ids = new List<Guid>();
            for (int i = 1; i <= 5; i++) { var last = main.Compose; World.Click(main.CommandButton(MailCommand.New)); var v = await main.ComposerAsync(last); v.SubjectBox.Text = "Draft number " + i; await v.Editor.TypeAsync("Text of number " + i); ids.Add(v.Id); }
            await World.UntilAsync(() => main.Drafts.Count(d => d.View != null) <= 3, "older editors to be put away");
            suite.Check(main.Drafts.Count >= 5, "every draft keeps its tab", main.Drafts.Count(d => d.View != null) + " live editors");
            World.Click(main.Drafts.First(d => d.Id == ids[0]).Tab); await World.UntilAsync(() => main.Compose?.Id == ids[0] && main.Compose.Ready, "the first one");
            suite.Check(main.Compose!.SubjectBox.Text == "Draft number 1" && (await main.Compose.Editor.HtmlAsync()).Contains("Text of number 1", StringComparison.Ordinal), "and comes back complete");
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
        }
    }
}

/// <summary>Scenario 11: every way a send can go wrong ends with exactly one delivery or with the draft still in hand.</summary>
sealed class SendingChecks : IChecks
{
    public string Area => "Uncertain send";
    public int Minimum => 24;
    public int Order => 16;

    public async Task RunAsync(Suite suite)
    {
        Guid held; string profile;
        var w = await World.OpenAsync(suite, "sending");
        await using (w)
        {
            var main = w.Main; await w.IndexedAsync(); var faults = w.Service.Faults; profile = w.Profile;
            async Task<ComposeView> Write(string subject)
            {
                var last = main.Compose; World.Click(main.CommandButton(MailCommand.New)); var v = await main.ComposerAsync(last);
                v.To.Add([new("Dana Whitfield", Mail.Dana)]); v.SubjectBox.Text = subject; await v.Editor.TypeAsync("Body of " + subject); return v;
            }
            int Copies(string subject) => w.Received(Mail.Dana, subject).Count;
            int Sent(string subject) => w.Service.Inspect(Mail.Sam).Count(i => i.Folder.Kind == FolderKind.Sent && Mail.Parse(i.Mime).Subject == subject);
            DraftState? State(Guid id) => w.Desk.Work.Outbox.Pending.FirstOrDefault(p => p.Draft == id)?.State;

            // Refused: nothing leaves, and the draft says why.
            var v = await Write("Refused once"); var id = v.Id; faults.RejectNext("The mailbox is over its sending limit.");
            World.Click(v.SendButton); await World.UntilAsync(() => State(id) == DraftState.Failed, "the refusal", 20);
            suite.Equal(0, Copies("Refused once"), "a refused message reaches nobody");
            var stored = await w.Desk.Work.Drafts.GetAsync(id, default);
            suite.Check(stored?.State == DraftState.Failed && stored.Problem?.Contains("sending limit", StringComparison.Ordinal) == true && stored.Html.Contains("Body of Refused once", StringComparison.Ordinal), "the draft is kept with the reason", stored?.Problem);
            suite.Check(w.Main.StatusText.Contains("sending limit", StringComparison.Ordinal), "and the window says so", w.Main.StatusText);
            await w.Desk.OpenDraftAsync(id); v = await main.ComposerAsync(); await World.UntilAsync(() => v.Id == id && v.Ready, "the failed draft");
            suite.Check(World.All<TextBlock>(v.Bars).Any(t => t.Text.Contains("sending limit", StringComparison.Ordinal)), "opening it shows the reason");
            World.Click(v.SendButton); await World.UntilAsync(() => Copies("Refused once") > 0, "the second attempt", 20); await World.SettleAsync(300);
            suite.Check(Copies("Refused once") == 1 && Sent("Refused once") == 1, "sending again delivers once");

            // Offline: waits, says so, and goes out by itself.
            v = await Write("Written offline"); id = v.Id; faults.Offline = true;
            World.Click(v.SendButton); await World.UntilAsync(() => State(id) == DraftState.Queued && main.Drafts.All(d => d.Id != id), "the queue"); await World.SettleAsync(600);
            suite.Check(Copies("Written offline") == 0 && State(id) == DraftState.Queued, "offline mail waits in the outbox");
            suite.Check(World.All<TextBlock>(main).Any(t => t.IsVisible && t.Text.Contains("Waiting for a connection", StringComparison.Ordinal)), "and the window shows that it is waiting");
            faults.Offline = false; await World.UntilAsync(() => Copies("Written offline") > 0, "the connection", 40); await World.SettleAsync(300);
            suite.Check(Copies("Written offline") == 1 && Sent("Written offline") == 1, "it goes out once when the connection returns");

            // No answer, message never arrived. No answer, message did arrive. Neither may end in two copies or none.
            v = await Write("Timed out"); id = v.Id; faults.TimeOutNextBeforeAcceptance(); World.Click(v.SendButton);
            await World.UntilAsync(() => Copies("Timed out") > 0, "the retry after a timeout", 45); await World.UntilAsync(() => State(id) == null, "the outbox to settle", 45); await World.SettleAsync(500);
            suite.Check(Copies("Timed out") == 1 && Sent("Timed out") == 1, "a message lost before acceptance is sent once more, and only once");
            v = await Write("Acknowledgement lost"); id = v.Id; faults.LoseNextAcknowledgement(); World.Click(v.SendButton);
            await World.UntilAsync(() => Copies("Acknowledgement lost") > 0, "the delivery", 20); await World.UntilAsync(() => State(id) == null, "the outbox to settle", 45); await World.SettleAsync(1500);
            suite.Check(Copies("Acknowledgement lost") == 1 && Sent("Acknowledgement lost") == 1, "a message whose acknowledgement was lost isn't sent twice");
            suite.Check(await w.Desk.Work.Drafts.GetAsync(id, default) == null && main.Drafts.All(d => d.Id != id), "and its draft is finished");

            // An expired session.
            v = await Write("Signed out"); id = v.Id; faults.SessionExpired = true; World.Click(v.SendButton); await World.UntilAsync(() => State(id) == DraftState.Queued, "the queue"); await World.SettleAsync(400);
            suite.Check(World.All<TextBlock>(main).Any(t => t.IsVisible && t.Text.Contains("sign in", StringComparison.OrdinalIgnoreCase)), "an expired session is named");
            faults.SessionExpired = false; await World.UntilAsync(() => Copies("Signed out") > 0, "the sign-in", 40); suite.Equal(1, Copies("Signed out"), "and the message goes out after signing in");

            // Impatient clicks, and a slow server.
            v = await Write("Clicked three times"); faults.SubmitDelay = TimeSpan.FromMilliseconds(400);
            v.SendButton.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); v.SendButton.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); v.SendButton.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await World.UntilAsync(() => Copies("Clicked three times") > 0, "the delivery", 20); await World.SettleAsync(900); faults.SubmitDelay = TimeSpan.Zero;
            suite.Equal(1, Copies("Clicked three times"), "clicking Send three times sends once");

            // Undo Send: within the pause nothing has left.
            w.Desk.Pref.HoldSeconds = 30; v = await Write("Taken back"); id = v.Id; World.Click(v.SendButton); await World.UntilAsync(() => State(id) == DraftState.Queued && main.Drafts.All(d => d.Id != id), "the pause");
            suite.Check(World.All<TextBlock>(main).Any(t => t.IsVisible && t.Text.StartsWith("Sending in", StringComparison.Ordinal)), "the pause before sending is counted down");
            await main.CancelSendAsync(); await World.UntilAsync(() => main.Compose is { Ready: true } c && c.Id == id, "the draft");
            suite.Check((await main.Compose!.Editor.HtmlAsync()).Contains("Body of Taken back", StringComparison.Ordinal) && Copies("Taken back") == 0 && State(id) == null, "taking it back returns the draft and nothing left");
            suite.Equal(0, w.Service.Inspect(Mail.Dana).Count(i => Mail.Parse(i.Mime).Subject == "Taken back"), "the recipient never saw it");

            // Discarding a message that waits in the Outbox.
            w.Desk.Pref.HoldSeconds = 2; v = await Write("Thrown away"); id = v.Id; World.Click(v.SendButton); await World.UntilAsync(() => State(id) == DraftState.Queued && main.Drafts.All(d => d.Id != id), "the pause");
            await w.Desk.DiscardAsync(id); await World.SettleAsync(3000);
            suite.Check(Copies("Thrown away") == 0 && Sent("Thrown away") == 0 && State(id) == null && await w.Desk.Work.Drafts.GetAsync(id, default) == null, "a message discarded while it waits never leaves");
            await w.Desk.UndoAsync(); await World.UntilAsync(() => main.Compose is { Ready: true } c && c.Id == id, "the restored draft");
            suite.Check(Copies("Thrown away") == 0 && (await w.Desk.Work.Drafts.GetAsync(id, default))?.State == DraftState.Editing, "Undo brings it back as a draft, not as a message on its way");

            // Closing during the pause.
            w.Desk.Pref.HoldSeconds = 2; v = await Write("Closed too soon"); held = v.Id; World.Click(v.SendButton); await World.UntilAsync(() => State(held) == DraftState.Queued, "the pause");
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
        }
        w = await World.OpenAsync(suite, "sending", profile);
        await using (w)
        {
            await World.UntilAsync(() => w.Received(Mail.Dana, "Closed too soon").Count > 0, "the message held at closing", 30); await World.SettleAsync(500);
            suite.Equal(1, w.Received(Mail.Dana, "Closed too soon").Count, "a message waiting when the window closed goes out once after the next start");
            suite.Check(w.Main.Drafts.All(d => d.Id != held), "and doesn't come back as a draft");
            // The practice service refuses every address that could belong to a real person.
            var main = w.Main; World.Click(main.CommandButton(MailCommand.New)); var v = await main.ComposerAsync(); v.To.Add([new("", Mail.Dana), new("", "someone@outside-the-practice-world.com")]); v.SubjectBox.Text = "Must not leave"; await v.Editor.TypeAsync("Text"); var id = v.Id; World.Click(v.SendButton);
            await World.UntilAsync(() => w.Desk.Work.Outbox.Pending.Any(p => p.Draft == id && p.State == DraftState.Failed), "the refusal", 20);
            suite.Equal(0, w.Received(Mail.Dana, "Must not leave").Count, "a message with a real-looking address is refused as a whole");
            suite.Check((await w.Desk.Work.Drafts.GetAsync(id, default))?.Problem?.Length > 10, "with the reason", (await w.Desk.Work.Drafts.GetAsync(id, default))?.Problem);
        }
    }
}