using System.Globalization;
using Correspo.Outgoing;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>How a draft leaves: what has to be true before, at which time it goes, and the notes that say what keeps it here or how it will arrive.</summary>
public sealed partial class ComposeView
{
    Task sending = Task.CompletedTask;

    public Task SendAsync() => sending.IsCompleted ? sending = SendNowAsync() : sending;
    async Task SendNowAsync()
    {
        if (!Ready || draft == null || finished || !IsEnabled) return;
        lines.Send.IsEnabled = false; long asked = Environment.TickCount64;
        try
        {
            // A message never leaves without a file its writer has already chosen.
            if ((await enclosed.FilesAsync()).Except(enclosed.Lost.Select(l => l.Why)).ToList() is { Count: > 0 } missing) { Block(missing); return; }
            if (enclosed.Lost.Count > 0 && Dialog.Ask(window, enclosed.Lost.Count == 1 ? "A file is missing" : "Files are missing", $"{string.Join(", ", enclosed.Lost.Select(l => l.Name))} could not be attached.", "Keep writing", "Send without " + (enclosed.Lost.Count == 1 ? "it" : "them")) != 1) return;
            foreach (var box in new[] { to, cc, bcc }) await box.ResolveAsync();
            await signature.Signing;
            // Asked before the save, so that whatever is typed meanwhile is in it.
            if (!await desk.StillToSendAsync(window, work, draft.Id)) return;
            dirty = true; var own = draft.Id;
            if (!await SaveAsync()) return;
            // Saved beside another version, this is a second message. The first may already be on its way, so its writer decides.
            if (draft.Id != own) { Block(["This draft was changed or sent somewhere else in the meantime, so nothing was sent from here. Your version is now a draft of its own."]); return; }
            // Told after the save, which brings in the last words typed. Those would take the note away again.
            if (new[] { to, cc, bcc }.SelectMany(b => b.Unseen(asked)).ToList() is { Count: > 0 } guessed) { Block(guessed); return; }
            if (draft.DeferUntil <= work.Now) { Block(["The time chosen for this email has passed. Choose another one, or send it without delay."]); return; }
            if (desk.Obstacle(Capability.Send) is { } why) { Block([why + " Your draft is saved."]); return; }
            var owner = work.AccountOf(account) ?? throw new MailException(MailError.NotFound, "The sending account is no longer connected.");
            var check = work.Outbox.Check(draft, owner);
            if (check.Blockers.Count > 0) { Block(check.Blockers); if (to.People.Count + cc.People.Count + bcc.People.Count == 0) to.Focus(true); return; }
            if (check.Warnings.Count > 0 && Dialog.Ask(window, "Send this message?", string.Join("\n\n", check.Warnings), "Send", "Keep writing") != 0) return;
            // One that waits for its time can be taken back until then, so it needs no pause of its own.
            await work.Outbox.QueueAsync(draft.Id, draft.DeferUntil != null ? TimeSpan.Zero : TimeSpan.FromSeconds(desk.Pref.HoldSeconds), CancellationToken.None);
            work.Mailbox.RememberRecipients(draft.To.Concat(draft.Cc).Concat(draft.Bcc));
            End(); if (draft.DeferUntil is { } due) SendTimes.Tell(desk, draft.Id, due);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (ex is not MailException) desk.Record(ex); Block(["Not sent. " + Desk.Explain(ex)]); }
        finally { lines.Send.IsEnabled = true; }
    }
    void Block(IReadOnlyList<string> why) { ShowBars(); foreach (var w in why) bars.Children.Insert(0, ReaderView.Bar("\uE7BA", w, true)); bars.Tag = "blockers"; lines.BarsAir(); }
    void ShowBars()
    {
        bars.Children.Clear(); bars.Tag = null;
        if (stuck) bars.Children.Add(ReaderView.Bar("\uE7BA", "The page you write on has ended and could not be opened again. What you wrote before your last sentence is saved.", true, ("Try again", editor.Reopen)).Id("Compose.Stuck"));
        else if (torn) bars.Children.Add(ReaderView.Bar("\uE7BA", MailEditorView.Torn, true, ("Close", () => { torn = false; ShowBars(); })).Id("Compose.Torn"));
        if (draft?.Problem != null) bars.Children.Add(ReaderView.Bar("\uE7BA", draft.Problem, true));
        const string leaves = "Unless you write something new here, it goes from this PC too when you close it.";
        if (turn is { } happened) bars.Children.Add(ReaderView.Bar("\uE7BA", happened switch
        {
            DraftTurn.Both => "This draft was also changed on another device. You see your version from this PC. The other one is in Deleted Items.",
            DraftTurn.Sent => "This email was sent from another device. " + (goes ? leaves : "What you see here is still a draft."),
            DraftTurn.Deleted => "This draft was deleted on another device. " + (goes ? leaves : "Here it is still a draft."),
            _ => "This draft is no longer in your mailbox. It may have been sent from another device. " + (goes ? leaves : "Here it is still a draft.")
        }, happened != DraftTurn.Both, ("Close", () => { turn = null; ShowBars(); _ = work.Online.ReadAsync(Id); })).Id("Compose.Elsewhere"));
        if (elsewhere is { } way && new[] { to, cc, bcc }.Any(b => b.People.Any(p => p.Same(way.Goes.Address)))) bars.Children.Add(ReaderView.Bar("\uE7BA", $"This answer goes to {way.Goes.Address}. The email came from {way.Came.Address}, and asks for answers to be sent there instead.", false));
        if (format == BodyFormat.PlainText) bars.Children.Add(ReaderView.Bar("\uE8A4", "This message will be sent as plain text. Formatting is left out, and pictures go along as files.", false, ("Use HTML", () => { format = BodyFormat.Html; ShowBars(); Touch(); })));
        if (defer is { } due) bars.Children.Add(ReaderView.Bar(Icons.Clock, due > work.Now ? $"Goes out {SendTimes.Words(due, work.Now)}.{(work.Outbox.HoldsHere(account) ? " Correspo has to be open then." : "")}" : $"This was to go out {SendTimes.Words(due, work.Now)}.", false, ("Change", AskTime), ("Send without delay", () => Defer(null))));
        lines.ShowTime(defer);
        if (importance != Importance.Normal) bars.Children.Add(ReaderView.Bar(importance == Importance.High ? "\uE8C9" : "\uE74B", importance == Importance.High ? "High importance." : "Low importance.", false, ("Clear", () => { importance = Importance.Normal; ShowBars(); Touch(); })));
        if (sensitivity != Sensitivity.Normal) bars.Children.Add(ReaderView.Bar("\uE72E", $"Marked {sensitivity.ToString().ToLowerInvariant()}.", false, ("Clear", () => { sensitivity = Sensitivity.Normal; ShowBars(); Touch(); })));
        lines.BarsAir();
    }

    void Defer(DateTimeOffset? at) { defer = at; ShowBars(); Touch(); }
    /// <summary>Sets a time without sending yet. Send then says what it will do.</summary>
    void AskTime() { if (SendTimeDialog.Ask(window, account, defer) is { } at) Defer(at); }
    /// <summary>What hangs at Send: at once, the times most people pick, and any other one.</summary>
    internal IEnumerable<Control> SendMenu()
    {
        var now = work.Now.LocalDateTime;
        yield return Option("Send now", () => { Defer(null); _ = SendAsync(); }, defer == null ? "Ctrl+Enter" : "", icon: Symbol(Icons.Sent, "Ink", 16)).Id("Send.Now");
        yield return new Separator();
        foreach (var o in SendTimes.For(now, CalendarBook.For(desk).Week)) yield return Option(o.Name, () => _ = SendAtAsync(new(o.At)), (o.At.Date > now.Date.AddDays(1) ? o.At.ToString("d MMM, ", CultureInfo.CurrentCulture) : "") + o.At.ToString("t", CultureInfo.CurrentCulture)).Id("Send." + o.At.ToString("ddHH", CultureInfo.InvariantCulture));
        yield return Option("Choose a time…", () => { if (SendTimeDialog.Ask(window, account, defer) is { } at) _ = SendAtAsync(at); }, icon: Symbol(Icons.Clock, "Ink", 16)).Id("Send.Choose");
    }
    /// <summary>The time stays with the draft when something still stops it from being sent.</summary>
    internal Task SendAtAsync(DateTimeOffset at) { if (!Ready) return Task.CompletedTask; Defer(at); return SendAsync(); }
}
