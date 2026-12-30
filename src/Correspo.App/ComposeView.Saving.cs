namespace Correspo.Shell;

/// <summary>How a draft is kept: when it is saved, what is read from the screen for that, and what has to be safe before the view may close.</summary>
public sealed partial class ComposeView
{
    readonly DispatcherTimer autosave = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly SemaphoreSlim gate = new(1, 1);
    /// <summary>The text as last loaded or saved. A difference means words the editor hasn't reported yet.</summary>
    string? seen;

    void Touch()
    {
        if (filling || finished) return;
        // Whoever types on without a pause is saved in between as well.
        long now = Environment.TickCount64; if (!dirty) since = now;
        dirty = touched = true; lines.Fields(); lines.Tell(""); if (!autosave.IsEnabled || now - since < Longest) { autosave.Stop(); autosave.Start(); }
        if (bars.Tag is "blockers") ShowBars();
    }
    /// <summary>What is just being said is about this draft, whichever window is in front.</summary>
    internal bool Speaking { get; private set; }
    /// <summary>How long a change may wait for a pause in the typing, in milliseconds.</summary>
    const int Longest = 4000; long since;
    /// <summary>The page ended before the last words were saved, and that it isn't there again.</summary>
    bool torn, stuck;
    /// <summary>The editor reports typing a moment after it happens. Words that were already saved when Send said why it can't send must not take that reason off the screen.</summary>
    async Task LateAsync()
    {
        try { if (await editor.HtmlAsync() != seen) Touch(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Touch(); }
        catch (OperationCanceledException) { }
    }
    /// <summary>Saves whatever is on screen. True only when the store has confirmed it.</summary>
    public async Task<bool> SaveAsync()
    {
        if (draft == null) return true;
        // The editor reports typing a moment after it happens. A save asked for in that moment takes those words along.
        if (Ready && !dirty && !finished && seen != null)
            try { if (await editor.HtmlAsync() != seen) Touch(); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { if (!disposed) dirty = true; }
        autosave.Stop();
        await gate.WaitAsync();
        try
        {
            if (!dirty || finished) return true;
            dirty = false;
            string html = Ready ? seen = await editor.HtmlAsync() : draft.Html;
            var next = draft with
            {
                Account = account, From = work.Named(identity.Address), SharedMailbox = identity.SharedMailbox, To = to.People.ToList(), Cc = cc.People.ToList(), Bcc = bcc.People.ToList(),
                UnresolvedTo = to.Unresolved, UnresolvedCc = cc.Unresolved, UnresolvedBcc = bcc.Unresolved, Subject = subject.Text, Html = html, Attachments = enclosed.All.ToList(), Missing = [.. enclosed.Lost.Select(l => l.Name)],
                Importance = importance, Sensitivity = sensitivity, ReadReceipt = readReceipt, DeliveryReceipt = deliveryReceipt, DeferUntil = defer, Format = format, SignatureId = signature.Id, Sealed = signature.Sealed, State = DraftState.Editing, Problem = null
            };
            try { draft = await work.Drafts.SaveAsync(next, CancellationToken.None); }
            catch (MailException ex) when (ex.Error == MailError.Conflict)
            {
                // Another window saved this draft. Neither version may be lost, so this one becomes its own draft.
                draft = await work.Drafts.SaveAsync(next with { Id = Guid.NewGuid(), Revision = 0, Token = null }, CancellationToken.None);
                desk.Writes(Id, false); Id = draft.Id; if (!disposed) desk.Writes(Id, true);
                desk.Say("This draft was also changed somewhere else. Your version is saved as a separate draft.", problem: true);
            }
            if (!dirty) lines.Tell("Saved " + CalendarTime.Clock(draft.Updated.LocalDateTime));
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            dirty = true; desk.Record(ex); lines.Tell(AddressLines.Unsaved);
            // While the page is on its way back, that is said at the draft itself.
            Speaking = true; try { if (editor.Ready) desk.Say("The draft could not be saved. Correspo keeps trying. " + Desk.Explain(ex), problem: true); } finally { Speaking = false; }
            if (!disposed) { autosave.Interval = TimeSpan.FromSeconds(4); autosave.Start(); }
            return false;
        }
        finally { if (!dirty) autosave.Interval = TimeSpan.FromMilliseconds(700); gate.Release(); }
    }
    /// <summary>The save before the view goes away. It waits for a send in progress and for files still being attached, and includes the words typed a moment ago.</summary>
    internal async Task<bool> KeepAsync()
    {
        await sending; await signature.Signing;
        TellWaiting(); await enclosed.FilesAsync();
        return await SaveAsync();
    }
    /// <summary>A send or a file is still in progress, so this draft can't be let go yet.</summary>
    internal bool Busy => !sending.IsCompleted || enclosed.Waiting || editor.Pasting;
    internal void TellWaiting() => enclosed.TellWaiting();
    /// <summary>Nothing more can be typed while the mailbox under this draft is being let go.</summary>
    internal void Seal(bool on) { IsEnabled = !on; editor.Visibility = on ? Visibility.Hidden : Visibility.Visible; }
    /// <summary>Called before the view closes. An untouched new draft disappears, anything else is kept.</summary>
    /// <param name="settled">Whoever closes has already saved this draft or was told to lose it, so nothing is asked or said again.</param>
    public async Task<bool> LeaveAsync(bool settled = false)
    {
        bool kept = await KeepAsync();
        if (finished || draft == null) return true;
        // One that also lies in the mailbox was begun somewhere else. Only looking at it must not throw it away there.
        // The first version of a draft can hold words as well: one that was kept beside another, or came along from another place. Those stay.
        if (!touched && draft.Revision <= 1 && (desk.Begun.Contains(Id) || Blank) && draft.State == DraftState.Editing && !await work.Online.LinkedAsync(Id))
        {
            finished = true;
            await desk.Guard(() => work.Drafts.DiscardAsync(Id, CancellationToken.None), "Could not remove the empty draft.");
            return true;
        }
        if (settled) return true;
        if (!kept) return Dialog.Ask(window, "This draft is not saved", "Correspo could not save your latest changes. Close anyway and lose them?", "Keep writing", "Close and lose changes") == 1;
        // Another device sent it or threw it away, and nothing new is in it. It said so, and it goes now.
        if (await work.Online.GoesAsync(Id)) return true;
        var id = Id; desk.Say("Draft kept in Drafts", "Discard", () => _ = desk.DiscardAsync(id, work));
        return true;
    }
    /// <summary>Saves the last words, removes the draft and closes the view. No save can come in between. When removing fails, the view stays usable.</summary>
    internal async Task DiscardAsync(Func<Guid, Task> remove)
    {
        enclosed.StopFiles();
        await KeepAsync(); await gate.WaitAsync();
        try { await remove(Id); finished = true; } finally { gate.Release(); }
        End();
    }
    void End() { finished = true; autosave.Stop(); Finished?.Invoke(); }
    /// <summary>Nobody wrote anything into it yet. Its signature doesn't count.</summary>
    bool Blank
    {
        get
        {
            if (draft is not { Mode: ComposeMode.New } d || d.To.Count + d.Cc.Count + d.Bcc.Count + d.Attachments.Count(a => a.ContentId == null) > 0 || d.Subject.Trim().Length > 0) return false;
            var page = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(d.Html); foreach (var s in page.QuerySelectorAll("[data-signature]").Concat(page.QuerySelectorAll(".correspo-closing").Where(c => c.TextContent.Trim() == desk.Company.Above().Trim())).ToList()) s.Remove();
            return page.Body is not { } body || body.TextContent.Trim().Length == 0 && body.QuerySelector("img,table") == null;
        }
    }
}
