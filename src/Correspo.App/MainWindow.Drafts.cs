using Correspo.Surface;

namespace Correspo.Shell;

public sealed partial class MainWindow
{
    /// <summary>One draft open in the right pane. Its tab stays in the title band while the user reads other mail.</summary>
    internal sealed class OpenDraftTab(Guid id, Button tab)
    {
        public Guid Id { get => View?.Id ?? id; } public Button Tab => tab; public ComposeView? View; public long Used; public string Title = "New message";
        /// <summary>Where its row stood when it was opened. The row may have left the list by the time the draft is gone.</summary>
        public int At = -1;
    }
    const int LiveEditors = 3;
    readonly List<OpenDraftTab> drafts = [];
    OpenDraftTab? active;
    internal IReadOnlyList<OpenDraftTab> Drafts => drafts;
    internal ComposeView? Compose => active?.View;

    public override void OpenDraft(Draft draft) { AddDraft(draft.Id, draft.Subject); ShowDraft(draft.Id, true); }
    OpenDraftTab AddDraft(Guid id, string subject)
    {
        if (drafts.FirstOrDefault(d => d.Id == id) is { } known) return known;
        OpenDraftTab d = null!;
        var b = TabButton(subject.Length > 0 ? subject : "New message", "\uE70F", () => ShowDraft(d.Id, true)).Id("Tab.Draft");
        var close = TabClose("Close. The draft is kept", () => _ = CloseDraftAsync(d));
        close.Click += (_, e) => e.Handled = true; ((StackPanel)b.Content).Children.Add(close);
        b.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; _ = CloseDraftAsync(d); } };
        // The keyboard stays where it is until something was let go.
        rests.On(b, () => ShowDraft(d.Id, false), ComposeView.Takes, carried => { ShowDraft(d.Id, true); d.View?.Take(carried); });
        d = new(id, b) { Title = subject }; drafts.Add(d); tabs.Children.Add(b); RememberDrafts(); Mark();
        return d;
    }
    void RememberDrafts() { if (!Desk.Connected || closing) return; Pref.OpenDrafts[Desk.Work.Kind] = drafts.Select(d => d.Id).ToList(); Desk.SavePreferences(); }

    /// <summary>Brings a draft into the right pane. The lists stay as they are.</summary>
    internal void ShowDraft(Guid id, bool focus)
    {
        if (Desk.Windows.OfType<DraftWindow>().FirstOrDefault(w => w.Draft == id) is { } window) { window.Activate(); return; }
        ShowCalendar(false); opening.Stop();
        var d = drafts.FirstOrDefault(x => x.Id == id) ?? AddDraft(id, "");
        if (active != null && active != d) _ = active.View?.SaveAsync();
        LeaveMessage(null); Uncover();
        active = d; d.Used = Environment.TickCount64; d.At = RowOf(id);
        bool fresh = d.View == null;
        if (fresh)
        {
            var view = new ComposeView(Desk, this, d.Id) { Ground = shades.Shade(readFrame) }; d.View = view; stage.Children.Add(view);
            view.TitleChanged += t => { d.Title = t; ((TextBlock)((StackPanel)d.Tab.Content).Children[1]).Bidi(t); d.Tab.Named(t); };
            view.Finished += () => Remove(d, true);
            view.CloseRequested += () => _ = CloseDraftAsync(d);
            view.PopOutRequested += () => _ = Desk.Guard(() => PopOutAsync(d), "Could not open the draft in its own window.");
            view.SurfaceKey += (_, e) => { if (Press(e.Key, e.Modifiers, PressFrom.Editor)) e.Handled = true; };
        }
        foreach (var other in drafts) other.View?.Show(other == d);
        reader.Visibility = Visibility.Collapsed; summaryPane.Visibility = Visibility.Collapsed; HideWaiting();
        Mark(); d.Tab.BringIntoView();
        if (fresh) _ = d.View!.OpenAsync(focus); else if (focus) _ = d.View!.FocusAsync(true);
        _ = EvictAsync();
    }
    /// <summary>Editors cost memory. Beyond three, the least recently used one is saved and rebuilt when needed.</summary>
    async Task EvictAsync()
    {
        foreach (var old in drafts.Where(d => d != active && d.View != null).OrderByDescending(d => d.Used).Skip(LiveEditors - 1).ToArray())
        {
            var view = old.View!;
            if (!await view.KeepAsync() || old == active || old.View != view) continue;
            stage.Children.Remove(view); var id = view.Id; view.Dispose(); old.View = null;
            if (old.Id != id) { int at = drafts.IndexOf(old); if (at >= 0) { drafts.RemoveAt(at); tabs.Children.Remove(old.Tab); AddDraft(id, old.Title); } }
        }
    }
    void ShowReader()
    {
        Uncover();
        if (active != null) { _ = active.View?.SaveAsync(); active = null; }
        foreach (var d in drafts) d.View?.Show(false);
        summaryPane.Visibility = Visibility.Collapsed; HideWaiting(); reader.Visibility = Visibility.Visible; Mark();
    }
    internal async Task CloseDraftAsync(OpenDraftTab d)
    {
        if (d.View != null && !await d.View.LeaveAsync()) return;
        Remove(d);
    }
    async Task PopOutAsync(OpenDraftTab d)
    {
        if (d.View == null || !await d.View.KeepAsync() || !drafts.Contains(d)) return;
        var id = d.Id; Remove(d); Desk.ComposeWindow(id);
    }
    int RowOf(Guid draft) { for (int i = 0; i < rows.Count; i++) if (rows[i].Key.IsLocalDraft && rows[i].Key.DraftId == draft) return i; return -1; }
    /// <param name="gone">The draft was sent or thrown away. Closed without that, it is still in Drafts.</param>
    void Remove(OpenDraftTab d, bool gone = false)
    {
        if (!drafts.Remove(d)) return;
        tabs.Children.Remove(d.Tab); bool shown = active == d; var id = d.Id;
        if (d.View is { } view) { stage.Children.Remove(view); view.Dispose(); d.View = null; }
        if (shown)
        {
            active = null;
            if (place.Scope.Kind == ScopeKind.Drafts) AmongDrafts(id, d.At, gone); else ReturnToReader();
            if (list.SelectedItems.Count == 1) list.FocusRow(list.SelectedItem!);
        }
        RememberDrafts(); Mark();
    }
    /// <summary>In Drafts, the next draft takes the place of one that was sent or thrown away. The email that was read before belongs to another list and stays out of it.</summary>
    void AmongDrafts(Guid id, int was, bool gone)
    {
        // The list may have been brought up to date in the meantime. What it chose then is already the right one.
        var chosen = list.SelectedItem as MessageItem; int at = RowOf(id); MessageItem? next = null;
        if (chosen != null && !(chosen.Key.IsLocalDraft && chosen.Key.DraftId == id)) next = chosen;
        else if (gone) next = at >= 0 ? rows.ElementAtOrDefault(at + 1) ?? rows.ElementAtOrDefault(at - 1) : rows.Count > 0 ? rows[Math.Clamp(was, 0, rows.Count - 1)] : null;
        choosing = true; if (next != null) list.SelectedItem = next; else list.UnselectAll(); choosing = false;
        place = place with { Selected = next?.Key, ReaderOffset = 0, Apart = false };
        if (next != null) { Reveal(next); _ = OpenAsync(next); }
        else { displayed = null; reader.Clear(); ShowReader(); }
        ShowCommands(); Summarise();
    }
    void ClearDrafts()
    {
        foreach (var d in drafts) { tabs.Children.Remove(d.Tab); if (d.View is { } v) { stage.Children.Remove(v); v.Dispose(); } }
        drafts.Clear(); active = null; ClearTabs(); HideWaiting(); reader.Visibility = Visibility.Visible; Mark();
    }

    // ---- Leaving -----------------------------------------------------------------------------------------------------

    Task<bool>? ending; CancellationTokenSource? waiting;
    /// <summary>One way out at a time. A second attempt while a message is being waited for brings the question back.</summary>
    Task<bool> EndAsync(Func<Task<bool>> run)
    {
        if (Reconsider()) return Task.FromResult(false);
        return ending = RunAsync();
        async Task<bool> RunAsync() { await Task.Yield(); return await run(); }
    }
    /// <summary>When something is already being let go, brings back what it waits for and returns true.</summary>
    internal bool Reconsider()
    {
        if (ending is not { IsCompleted: false }) return false;
        waiting?.Cancel(); foreach (var v in Writing()) v.TellWaiting();
        return true;
    }
    ComposeView[] Writing() => drafts.Select(d => d.View).Concat(Desk.Windows.OfType<DraftWindow>().Select(w => w.Compose)).OfType<ComposeView>().ToArray();
    /// <summary>Makes everything safe before the mailbox is let go: files still being attached, waiting messages, every draft and every window. False leaves it all in use.</summary>
    async Task<bool> SettleAsync(bool close)
    {
        if (!await Preferences.SettleAsync(Desk)) return false;
        if (!Desk.Connected) return true;
        if (Desk.Work.Outbox.Pending.Where(p => p is { Scheduled: true, Here: true }).OrderBy(p => p.Due).ToList() is [{ Due: { } next }, ..] planned)
        {
            bool one = planned.Count == 1; string app = close ? "Correspo" : "this mailbox";
            if (Dialog.Ask(this, one ? "An email is scheduled" : $"{planned.Count} emails are scheduled", $"{(one ? "It goes" : "The first one goes")} out {SendTimes.Words(next, Desk.Work.Now)}. Correspo sends {(one ? "it" : "them")} itself, so {app} has to be open then. Otherwise {(one ? "it goes" : "they go")} out when you open {app} again.", close ? "Close anyway" : "Switch anyway", close ? "Keep Correspo open" : "Stay in this mailbox") != 0) return false;
        }
        // What takes time happens while the window can still be used.
        // Meanwhile another message can be sent or another file chosen, so it ends only when nothing is left.
        do
        {
            foreach (var v in Writing()) await v.KeepAsync();
            if (!await OutboxClearAsync(close)) return false;
        } while (Writing().Any(v => v.Busy));
        // A delete or a move that was made a moment ago is still on its way.
        await Task.WhenAny(Desk.Unanswered, Task.Delay(5000));
        var all = Writing(); bool safe = true;
        foreach (var v in all) v.Seal(true);
        foreach (var v in all)
            if (safe && !await v.KeepAsync()) safe = close && Dialog.Ask(this, "A draft is not saved", "Correspo could not save your latest changes to a draft. Close anyway and lose them?", "Keep Correspo open", "Close and lose changes") == 1;
        if (safe)
        {
            await RememberAsync(); Pref.Places[Desk.Work.Kind] = place; Pref.OpenDrafts[Desk.Work.Kind] = drafts.Select(d => d.Id).ToList();
            foreach (var w in Desk.Windows.OrderBy(w => w is DraftWindow).ToArray())
            {
                if (w is DraftWindow d) await d.CloseAsync(true); else w.Close();
                // A window with a question of its own may stay. Then the mailbox under it stays too.
                if (safe = !Desk.Windows.Contains(w)) continue;
                break;
            }
        }
        if (!safe) foreach (var v in all) v.Seal(false);
        return safe;
    }
    /// <summary>Saves whatever is being written, in this window and in others.</summary>
    async Task<bool?> KeepOpenAsync() { var all = Writing(); if (all.Length == 0) return null; bool safe = true; foreach (var v in all) safe &= await v.SaveAsync(); return safe; }
    /// <summary>Mail leaves only while its mailbox is open, so a message still on its way is never left behind in silence.</summary>
    async Task<bool> OutboxClearAsync(bool close)
    {
        var work = Desk.Work;
        while (OnItsWay(work).Where(p => p is { Scheduled: false, Open: false }).ToList() is { Count: > 0 } left)
        {
            bool unsure = left.Any(p => p.State == DraftState.Checking), one = left.Count == 1;
            bool soon = work.Provider.Connection == Connection.Online && left.All(p => p.Due is not { } due || due - work.Now < TimeSpan.FromMinutes(2));
            string title = unsure ? "A message may not have been sent yet" : one ? "A message has not been sent yet" : $"{left.Count} messages have not been sent yet";
            string text = (unsure ? "Correspo is still checking whether it was sent." : one ? "It is still in the Outbox." : "They are still in the Outbox.") + $" Correspo continues with {(one ? "it" : "them")} the next time you open {(close ? "Correspo" : "this mailbox")}.";
            string[] options = [close ? "Close and send next time" : "Switch and send later", close ? "Keep Correspo open" : "Stay in this mailbox"];
            int answer = Dialog.Ask(this, title, text, soon ? ["Wait and send", .. options] : options); if (!soon && answer >= 0) answer++;
            if (answer != 0) return answer == 1;
            using var stop = waiting = new();
            Show(new(close ? "Correspo closes as soon as the message has gone. Close it again to choose something else." : "The mailbox changes as soon as the message has gone. Choose it again to choose something else."));
            try { while (OnItsWay(work).Any(p => !p.Scheduled)) await Task.Delay(100, stop.Token); }
            catch (OperationCanceledException) { continue; }
            finally { waiting = null; }
            // Taken back to be written in again, or failed: its writer is needed, so everything stays. One that is thrown away passes through the same state for a moment.
            foreach (var p in left)
                for (int look = 0; await work.Drafts.GetAsync(p.Draft, CancellationToken.None) is { State: DraftState.Editing or DraftState.Failed } back; look++)
                {
                    if (look == 6 || back.State == DraftState.Failed) return false;
                    await Task.Delay(50);
                }
        }
        return true;
    }

    // ---- A message that waits in the Outbox --------------------------------------------------------------------------

    internal static IEnumerable<SendProgress> OnItsWay(Workspace work) => work.Outbox.Pending.Where(p => p.State is DraftState.Queued or DraftState.Sending or DraftState.Checking);
    readonly StackPanel waitingPane = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(24), Visibility = Visibility.Collapsed };
    readonly TextBlock waitingTitle = Wrapped("", "Ink", 20), waitingWhat = Wrapped("", "Ink", 14), waitingText = Wrapped("", "Sub", 14), waitingSign = Symbol(Icons.Clock, "AccentMark", 28); Button waitingEdit = null!, waitingTime = null!, waitingNow = null!, waitingWent = null!, waitingBack = null!; Guid? waitingFor;
    FrameworkElement BuildWaiting()
    {
        waitingTitle.FontWeight = FontWeights.SemiBold; waitingTitle.TextAlignment = waitingWhat.TextAlignment = waitingText.TextAlignment = TextAlignment.Center; waitingWhat.Margin = new(0, Space.X4, 0, 0); waitingText.Margin = new(0, Space.X2, 0, 0); waitingTitle.Id("Waiting.Title"); waitingSign.HorizontalAlignment = HorizontalAlignment.Center; waitingSign.Margin = new(0, 0, 0, Space.X4);
        Button Make(string name, string id, Action<Guid> run) { var b = Btn(name, LabelText(name), () => { if (waitingFor is { } draft) run(draft); }).Id(id); b.Tint("Field"); b.Padding = new(14, 7, 14, 7); b.Margin = new(Space.X1, Space.X1, Space.X1, Space.X1); b.ToolTip = null; return b; }
        waitingTime = Make("Change time…", "Waiting.Time", id => _ = SendTimes.AskAsync(this, id)); waitingNow = Make("Send now", "Waiting.Now", id => _ = SendTimes.MoveAsync(Desk, id, null)); waitingEdit = Make("Cancel and edit", "Waiting.Edit", id => _ = Desk.OpenDraftAsync(id));
        var choices = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, Space.X4, 0, 0) }; waitingWent = Make("It arrived", "Waiting.Went", id => Decide(id, true)); waitingBack = Make("Make it a draft again", "Waiting.Back", id => Decide(id, false));
        foreach (var b in new[] { waitingTime, waitingNow, waitingEdit, waitingWent, waitingBack }) choices.Children.Add(b);
        foreach (var part in new UIElement[] { waitingSign, waitingTitle, waitingWhat, waitingText, choices }) waitingPane.Children.Add(part);
        return waitingPane;
    }
    void Decide(Guid id, bool went) => _ = Desk.Guard(async () =>
    {
        if (!await Desk.Work.Outbox.DecideAsync(id, went, Desk.Work.Life)) Show(new("This has been settled meanwhile.")); else if (!went) { Show(new("The message is a draft again. Nobody gets it until you send it.")); await Desk.OpenDraftAsync(id); }
    }, "Could not change that.");
    void HideWaiting() { waitingFor = null; waitingPane.Visibility = Visibility.Collapsed; }
    /// <summary>Selecting a message that is on its way only shows where it stands. Taking it back needs a clear request.</summary>
    void ShowWaiting(SendProgress p)
    {
        if (waitingFor != p.Draft) { LeaveMessage(null); ShowReader(); }
        waitingFor = p.Draft; waitingPane.Visibility = Visibility.Visible; reader.Visibility = Visibility.Hidden;
        waitingTitle.Text = p is { Scheduled: true, Due: { } goes } ? $"Goes out {SendTimes.Words(goes, Desk.Work.Now)}" : p.State switch { DraftState.Queued => "This message is waiting to be sent", DraftState.Sending => "This message is being sent", _ => p.Open ? "Nobody can tell whether this was sent" : "Correspo is checking whether this was sent" };
        var h = p.Scheduled || p.Open ? rows.FirstOrDefault(r => r.Key.IsLocalDraft && r.Key.DraftId == p.Draft)?.Header : null; waitingWhat.Text = h == null ? "" : $"{(h.Subject.Length > 0 ? h.Subject : "(No subject)")}\nTo {string.Join(", ", h.To.Concat(h.Cc).Select(a => a.Display))}"; waitingWhat.Show(h != null);
        waitingText.Text = p.Open ? "The connection was lost at the very last moment, and your mail service doesn't show what became of it. Correspo doesn't send it again by itself, because people could get it twice. Ask somebody it went to." : p.Scheduled ? p.Here ? "Correspo sends it itself, so it has to be open then. If it isn't, the email goes out when you open Correspo again." : (h == null ? Desk.Work.Provider.Info.Name : Desk.Work.Provider.InfoOf(h.Key.Account).Name) + " sends it, even when this PC is off." : p.State == DraftState.Queued && Desk.Work.Provider.Connection != Connection.Online ? p.Message + "." : ""; waitingText.Show(waitingText.Text.Length > 0);
        waitingEdit.Show(p.CanCancel); waitingTime.Show(p.Scheduled); waitingNow.Show(p.Scheduled); waitingSign.Show(p.Scheduled); waitingWent.Show(p.Open); waitingBack.Show(p.Open);
    }

    // ---- Outbox ------------------------------------------------------------------------------------------------------

    void OnSending(SendProgress p)
    {
        if (p.State == DraftState.Sent) Show(new(p.Message));
        if (waitingFor == p.Draft)
        {
            if (OnItsWay(Desk.Work).FirstOrDefault(x => x.Draft == p.Draft) is { } now) ShowWaiting(now);
            else if (SendTimes.Moving(p.Draft)) { }
            else if (p.State == DraftState.Failed && !InCalendar) ShowDraft(p.Draft, false);
            else ReturnToReader();
        }
        ShowOutgoing(); if (!refresh.IsEnabled) refresh.Start();
    }
    void ShowOutgoing()
    {
        if (!Desk.Connected || closing) return;
        var all = Desk.Work.Outbox.Pending; var failed = all.Where(p => p.State == DraftState.Failed).ToList(); var pending = OnItsWay(Desk.Work).Where(p => !p.Scheduled).OrderBy(p => p.Due ?? DateTimeOffset.MaxValue).ToList(); var planned = all.Where(p => p is { Scheduled: true, Due: not null }).OrderBy(p => p.Due).ToList();
        double left = pending.FirstOrDefault()?.Due is { } due ? (due - Desk.Work.Now).TotalSeconds : 0; bool counting = left is > 0 and < 120;
        if (counting) countdown.Start(); else countdown.Stop();
        // A refusal stays here until the draft is changed, sent or discarded. Only a running countdown is more urgent.
        unsent = failed.Count == 0 || counting ? null : (failed.FirstOrDefault(p => p.Draft != active?.Id) ?? failed[0]).Draft;
        cancellable = unsent != null ? null : pending.FirstOrDefault(p => p.CanCancel)?.Draft;
        plans = unsent == null && pending.Count == 0 && planned.Count > 0; var open = pending.Where(p => p.Open).ToList(); doubt = unsent == null && cancellable == null && open.Count > 0 ? open[0].Draft : null;
        outgoing.Text = doubt != null ? open.Count == 1 ? "Nobody can tell whether 1 message was sent" : $"Nobody can tell whether {open.Count} messages were sent" : plans ? (planned.Count == 1 ? "1 email goes out " : $"{planned.Count} emails scheduled, the first ") + SendTimes.Short(planned[0].Due!.Value, Desk.Work.Now) : unsent != null ? $"{Plural(failed.Count, "message")} {(failed.Count == 1 ? "was" : "were")} not sent" : pending.Count > 1 ? $"{pending.Count} messages in the Outbox" : counting && pending[0].State == DraftState.Queued ? $"Sending in {Math.Ceiling(left):0} s" : pending.FirstOrDefault()?.Message ?? "";
        outgoing.SetResourceReference(TextBlock.ForegroundProperty, unsent != null ? "Problem" : "Sub"); outgoing.ToolTip = all.Count > 0 ? string.Join("\n", all.Select(p => p.Message)) : null;
        ShowUnsent(failed);
        MarkOutgoing(); outgoingAction.Show(unsent != null || cancellable != null || plans || doubt != null); ((TextBlock)outgoingAction.Content).Text = plans || doubt != null ? "Show" : unsent != null ? "Open draft" : "Cancel"; outgoingAction.Named(doubt != null ? "Show the message that may not have been sent" : plans ? "Show scheduled emails" : unsent != null ? "Open the message that was not sent" : "Cancel sending");
    }
    /// <summary>A row in the list says the same about an unsent message as the Outbox does.</summary>
    void MarkOutgoing()
    {
        var all = Desk.Work.Outbox.Pending;
        foreach (var r in rows) if (r.Key.IsLocalDraft) r.Stage = all.FirstOrDefault(p => p.Draft == r.Key.DraftId) switch { { Scheduled: true, Due: { } due } => "Sends " + SendTimes.Short(due, Desk.Work.Now), { State: DraftState.Failed } => "Not sent", { Open: true } => "Sent?", { State: DraftState.Queued or DraftState.Sending or DraftState.Checking } => "Waiting", _ => "Draft" };
    }
    readonly Decorator unsentBar = new() { Visibility = Visibility.Collapsed };
    string unsentShown = "";
    /// <summary>The bar for mail that was not sent: what happened, in the service's own words, and the two things to do about it. It stays until every such message is sent, changed or discarded.</summary>
    void ShowUnsent(IReadOnlyList<SendProgress> failed)
    {
        var first = failed.FirstOrDefault(p => p.Draft != active?.Id) ?? failed.FirstOrDefault();
        string text = first == null ? "" : $"{Plural(failed.Count, "message")} {(failed.Count == 1 ? "was" : "were")} not sent. {(failed.Count == 1 ? first.Message : "")}".TrimEnd(), shown = first == null ? "" : first.Draft + text;
        if (shown == unsentShown) return;
        unsentShown = shown; unsentBar.Show(first != null); unsentBar.Child = null; if (first == null) return;
        var id = first.Draft;
        var bar = ReaderView.Bar(Icons.Warning, text, true, ("Open draft", () => _ = Desk.OpenDraftAsync(id)), ("Try again", () => _ = Desk.Guard(() => SendAgainAsync(id), "Could not send the message.")));
        // It begins and ends with the panes under it.
        bar.Margin = new(Space.X2, Space.X2, Space.X2, 0); unsentBar.Child = bar;
    }
    /// <summary>A draft that is open is sent as it stands on screen, with what was typed since. One that is closed goes back to the Outbox as it was saved.</summary>
    internal async Task SendAgainAsync(Guid id)
    {
        ComposeView? View() => drafts.FirstOrDefault(d => d.Id == id)?.View ?? Desk.Windows.OfType<DraftWindow>().FirstOrDefault(d => d.Draft == id)?.Compose;
        // Sent as it was stored while it is still opening, it would stay open beside the message on its way, ready to be sent a second time.
        for (int i = 0; i < 400 && View() is { Ready: false }; i++) await Task.Delay(50);
        if (View() is not { } view) { if (await Desk.StillToSendAsync(this, Desk.Work, id)) await Desk.Work.Outbox.RetryAsync(id, default); }
        else if (view.Ready) await view.SendAsync();
        else throw new MailException(MailError.Timeout, "The draft is still opening. Try again in a moment.");
    }
    /// <summary>Goes to the email nobody can tell about, where its writer can decide.</summary>
    async Task ShowDoubtAsync(Guid id)
    {
        if (await Desk.Work.Drafts.GetAsync(id, default) is { } d) Go(new Place(new ListScope(ScopeKind.Drafts), Selected: MessageKey.ForDraft(d.Account, id)));
    }
    Guid? cancellable, unsent, doubt; bool plans;
    Task OutgoingAsync()
    {
        if (doubt is { } unclear) return ShowDoubtAsync(unclear);
        if (!plans) return unsent is { } id ? Desk.OpenDraftAsync(id) : CancelSendAsync();
        Go(new Place(new ListScope(ScopeKind.Drafts))); return Task.CompletedTask;
    }
    internal async Task CancelSendAsync()
    {
        if (cancellable is not { } id) return;
        await Desk.Guard(async () =>
        {
            if (await Desk.Work.Outbox.CancelAsync(id, Desk.Work.Life)) { Show(new("Not sent. The message is a draft again.")); await Desk.OpenDraftAsync(id); }
            else Show(new("Too late to cancel. The message has already been submitted.", Problem: true));
        }, "Could not cancel.");
        ShowOutgoing();
    }

    // ---- Keys --------------------------------------------------------------------------------------------------------

    internal enum PressFrom { List, Reader, Editor, Field }
    void OnKey(object sender, KeyEventArgs e)
    {
        // The keys some keyboards have for it, as in a browser.
        if (e.Key is Key.BrowserBack or Key.BrowserForward && Welcome == null) { e.Handled = true; Travel(e.Key == Key.BrowserForward); return; }
        var key = e.Key == Key.System ? e.SystemKey : e.Key; if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt) return;
        if (MailEditorView.Wrote(e)) return;
        // Where the key was pressed and not what WPF takes for focused, which is nothing at all while a page has the keyboard.
        var focus = e.OriginalSource as DependencyObject;
        var from = focus != null && Ancestor<ComposeView>(focus) != null ? PressFrom.Editor : focus is TextBox or ComboBox ? PressFrom.Field : focus != null && Ancestor<ReaderView>(focus) != null ? PressFrom.Reader : PressFrom.List;
        if (Press(key, With(e), from, e.IsRepeat)) e.Handled = true;
    }
    protected override void Travel(bool ahead) { if (Welcome == null) _ = TravelAsync(ahead); }
    /// <summary>Focus decides what a key does. Editing keys never reach mail commands from a field or an editor.</summary>
    /// <param name="again">The key is being held down.</param>
    internal bool Press(Key key, ModifierKeys mods, PressFrom from, bool again = false)
    {
        // Behind the introduction there is no mail to act on.
        if (Welcome != null) return false;
        const ModifierKeys ctrl = ModifierKeys.Control, shift = ModifierKeys.Shift;
        void Run(Func<Task> run) => Dispatcher.InvokeAsync(run);
        void Do(Action run) => Dispatcher.InvokeAsync(run);
        // Also from inside a page or a draft, as in a browser. The draft is kept.
        if (Back(key, mods) is { } back) { if (!again) Do(() => Travel(!back)); return true; }
        if (from == PressFrom.Editor && active?.View?.Press(key, mods) == true) return true;
        switch (key, mods)
        {
            case (Key.E, ctrl) when from != PressFrom.Editor: case (Key.F3, 0): Do(() => { ShowCalendar(false); query.Focus(); query.SelectAll(); }); return true;
            case (Key.E, ctrl | shift) when from != PressFrom.Editor: Do(FocusListSearch); return true;
            // The email on screen is searched from wherever the keyboard is, as a page is in a browser.
            case (Key.F, ctrl) or (Key.F4, 0) when from != PressFrom.Editor && !calendarFrame.IsVisible && Front.IsVisible && Front.Row != null: Do(Front.OpenFind); return true;
            case (Key.F9, 0): case (Key.F5, 0): case (Key.M, ctrl) when from != PressFrom.Editor: Run(SyncAsync); return true;
            case (Key.F6, 0): Do(() => CyclePanes(1)); return true;
            case (Key.F6, shift): Do(() => CyclePanes(-1)); return true;
            case (Key.M, ctrl | shift): case (Key.N, ctrl): Run(() => Commands.RunAsync(this, MailCommand.New, Chosen)); return true;
            case (Key.D1, ctrl): Do(() => ShowCalendar(false)); return true;
            case (Key.D2, ctrl): Do(() => ShowCalendar(true)); return true;
            case (Key.D3, ctrl): Do(() => Tools.People(this)); return true;
            case (Key.W, ctrl): Do(CloseFront); return true;
            case (Key.OemComma, ctrl): Do(() => Preferences.Open(this)); return true;
        }
        // While a draft is on screen, taking back, bringing back and pasting mean its text, wherever was clicked last. (The owner's decision, 29 December 2026.)
        // The next draft in the list opens by itself when one is thrown away. Until somebody writes in it, nobody is writing, and the thrown one comes back.
        if (from is PressFrom.List or PressFrom.Reader && DraftShown is { } draft && ComposeView.Its(key, mods) && !(key == Key.Z && mods == ctrl && Desk.UndoesDraft && !draft.Written)) return draft.Press(key, mods);
        // Without one it always means the last thing done to mail, whatever was clicked since.
        if (key == Key.Z && mods == ctrl && from is PressFrom.List or PressFrom.Reader && !calendarFrame.IsVisible) { if (!again) Run(Desk.UndoAsync); return true; }
        if (from is PressFrom.Editor || calendarFrame.IsVisible) return false;
        if (from == PressFrom.Field && !(key is Key.R && mods.HasFlag(ctrl))) return false;
        if (key == Key.Escape && mods == 0)
        {
            if (place.Scope.Kind == ScopeKind.Search) { Run(LeaveSearchAsync); return true; }
            return false;
        }
        if (key == Key.I && mods == (ctrl | shift)) { Go(new Place(ListScope.Latest, BoxFilter.Inbox)); return true; }
        if (key == Key.O && mods == (ctrl | shift)) { Go(new Place(new ListScope(ScopeKind.Drafts))); return true; }
        if (key == Key.Y && mods == ctrl) { Do(() => { if (Desk.Work.Primary is { } a && FolderPicker.Ask(this, "Go to folder", a.Id) is { } f) Go(new Place(ListScope.Folder(f.Account, f.Id))); }); return true; }
        if (key == Key.Enter && mods == 0 && list.IsKeyboardFocusWithin) { Run(() => Commands.RunAsync(this, MailCommand.Open, Selection)); return true; }
        if (key == Key.Space && mods is 0 or shift && list.IsKeyboardFocusWithin && reader.Row != null && aside == null) { Run(() => PageAsync(mods == shift)); return true; }
        bool message = from == PressFrom.Reader || list.IsKeyboardFocusWithin;
        if (Shortcuts.For(key, mods, message) is not { } command) return false;
        // One press, one email. A key that is held down would go on to the next ones, which nobody has seen yet.
        if (again) return true;
        // The email on screen is the one that is meant. In front of the list that is a tab, although the list may still have the keyboard.
        var rowsNow = aside != null || from == PressFrom.Reader && Front.Row != null ? [Front.Row ?? aside!.Row] : list.IsKeyboardFocusWithin && list.SelectedItems.Count > 0 ? Selection : Chosen;
        Run(() => Commands.RunAsync(this, command, rowsNow));
        return true;
    }
    /// <summary>The draft on screen. Null while mail or the calendar is.</summary>
    internal ComposeView? DraftShown => calendarFrame.IsVisible || news != null ? null : active?.View;
    /// <summary>Closes the tab on screen: the calendar, a draft, which is kept, or an email. The Mail tab stays, since it is Correspo itself.</summary>
    void CloseFront()
    {
        if (calendarFrame.IsVisible) ShowCalendar(false); else if (news != null) CloseNews(); else if (active is { } draft) _ = CloseDraftAsync(draft); else if (aside is { } mail) CloseTab(mail);
    }
    /// <summary>Space pages through the open email, then moves to the next one, as in Outlook.</summary>
    async Task PageAsync(bool up)
    {
        double before = await reader.OffsetAsync(), page = Math.Max(80, reader.Body.ActualHeight / reader.Body.Zoom - 60);
        await reader.Body.ScrollToAsync(Math.Max(0, before + (up ? -page : page)));
        if (Math.Abs(await reader.OffsetAsync() - before) > 1) return;
        int at = list.SelectedIndex + (up ? -1 : 1);
        if (at >= 0 && at < rows.Count) { list.SelectedIndex = at; Reveal(rows[at]); list.FocusRow(rows[at]); }
    }
    internal override void Pass(int step) { Activate(); CyclePanes(step, step > 0 ? 2 : 0); }
    /// <param name="from">The part it goes on from, for whoever comes from the cards of saved files. They stand between the last part and the first.</param>
    void CyclePanes(int step, int? from = null)
    {
        var stops = new List<Action> { () => { if (sideFrame.IsVisible) { if (subjectRows.Count > 0) subjects.FocusRow(subjects.SelectedItem ?? subjectRows[0]); else subjectQuery.Focus(); } }, () => { if (rows.Count > 0) list.FocusRow(list.SelectedItem ?? rows[0]); else list.Focus(); }, () => { if (active?.View is { } v) _ = v.FocusAsync(true); else if (waitingFor != null) waitingEdit.Focus(); else Front.Body.Focus(); } };
        int now = from ?? (sideFrame.IsKeyboardFocusWithin ? 0 : listFrame.IsKeyboardFocusWithin ? 1 : 2);
        if (from == null && (now, step) is (2, > 0) or (0, < 0) && Saved?.Reach() == true) return;
        int next = (now + step + 3) % 3;
        if (next == 0 && !sideFrame.IsVisible) next = (next + step + 3) % 3;
        stops[next]();
    }
}
