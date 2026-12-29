using System.Windows.Controls.Primitives;

namespace Correspo.Shell;

/// <summary>What an event carries besides its fields: files, options, answers and drafts, and how its window steps aside while the service works.</summary>
public sealed partial class MeetingWindow
{
    bool hide, asks, offers; IReadOnlyList<string> categories;
    readonly TextBlock notes = Wrapped("", "Sub", Type.Secondary); readonly StackPanel responses = new(), arriving = new(); readonly WrapPanel tags = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly AttachmentStrip strip; readonly DockPanel stripRow;
    static StackPanel Stack(params UIElement[] parts) { var s = new StackPanel(); foreach (var p in parts) s.Children.Add(p); return s; }
    internal AttachmentStrip Files => strip; internal string NotesText => notes.Visibility == Visibility.Visible ? notes.Text : ""; internal StackPanel Responses => responses; internal RecipientBox Rooms => rooms; internal string StateText => state.Text; internal bool Away => away;

    // ---- Files -------------------------------------------------------------------------------------------------------

    /// <summary>The files on the event, each kept as the one object it began as, so a second attempt knows what the first has brought up already.</summary>
    readonly List<(EventFile File, KeptFile? Kept)> files = []; bool filesTouched, filesKnown = true; Task arrival = Task.CompletedTask;
    void TakeFiles(CalendarEvent now, UnsavedEvent? unsaved)
    {
        var added = unsaved?.Added ?? []; filesTouched = unsaved != null && (now.Files != null || added.Count > 0);
        if (now.Files is { } there) files.AddRange(there.Where(f => f.Id.Length > 0).Select(f => (f, (KeptFile?)null))); else filesKnown = !now.HasFiles;
        files.AddRange(added.Select(k => (UnsavedEvent.Open(book.Work, id, k), (KeptFile?)k)));
    }
    async Task LoadFilesAsync()
    {
        ShowFiles(); if (filesKnown) return;
        bool done = await Desk.Guard(async () =>
        {
            var there = await book.Provider!.EventFilesAsync(before, book.Work.Life); if (gone) return;
            before = before with { Files = there }; files.InsertRange(0, there.Select(f => (f, (KeptFile?)null))); filesKnown = true; ShowFiles();
        }, "The files on this event could not be loaded.");
        if (!done && !gone) { arriving.Children.Clear(); arriving.Children.Add(ReaderView.Bar(Icons.Warning, "The files on this event could not be loaded.", true, ("Try again", () => { arriving.Children.Clear(); _ = LoadFilesAsync(); }))); Rows(); }
    }
    void Rows() { stripRow.Show(files.Count > 0 || arriving.Children.Count > 0); Fit(); }
    void ShowFiles()
    {
        strip.Show([.. files.Select(f => new AttachmentItem(f.File.Name, f.File.ContentType, f.File.Size, AttachmentKind.File, cancel => ReadAsync(f.File, cancel), Remove: !mine ? null : () => { files.Remove(f); filesTouched = true; ShowFiles(); Touch(); }))]);
        Rows();
    }
    async Task<byte[]> ReadAsync(EventFile f, CancellationToken cancel)
    {
        if (f.Open == null) return await book.Provider!.EventFileAsync(before, f, cancel);
        await using var from = f.Open(); using var all = new MemoryStream(); await from.CopyToAsync(all, cancel); return all.ToArray();
    }
    /// <summary>The files opened last, then a file from anywhere, as in a message.</summary>
    void OfferFiles()
    {
#if CHECKS
        if (ComposeView.Picked != null) { PickFiles(); return; }
#endif
        _ = AttachMenu.ShowAsync(tools.Children.OfType<Button>().First(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Event.Attach"), [], PickFiles, path => _ = AttachAsync([path]));
    }
    void PickFiles()
    {
#if CHECKS
        if (ComposeView.Picked != null) { _ = AttachAsync(ComposeView.Picked()); return; }
#endif
        if (FilePick.Open(this, "Attach files", "All files|*.*", many: true) is { Length: > 0 } chosen) _ = AttachAsync(chosen);
    }
    void TakeDrops()
    {
        AllowDrop = true;
        DragOver += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(typeof(MessageRow[]))) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) { e.Handled = true; _ = AttachAsync(paths); }
            else if (e.Data.GetData(typeof(MessageRow[])) is MessageRow[] rows)
            {
                e.Handled = true;
                foreach (var r in rows.Where(r => !r.Key.IsLocalDraft)) _ = BringAsync(Shell.Files.Titled(r.Header.Subject, ".eml"), async cancel => { var bytes = await Desk.ExportAsync(r, cancel, book.Work); return () => new MemoryStream(bytes); });
            }
        };
    }
    /// <summary>Files on the clipboard. A text field can't take them, so they go to the event wherever the cursor is.</summary>
    static string[] Clipped()
    {
        try { return Clipboard.ContainsFileDropList() ? [.. Clipboard.GetFileDropList().OfType<string>()] : []; }
        catch (System.Runtime.InteropServices.ExternalException) { return []; }
    }
    public Task AttachAsync(IReadOnlyList<string> paths) => Task.WhenAll(paths.Select(p => BringAsync(Path.GetFileName(p), _ => Task.FromResult<Func<Stream>>(() => File.OpenRead(p)))).ToList());
    /// <summary>Takes files in one after the other. One that takes a while is shown and can be stopped.</summary>
    Task BringAsync(string name, Func<CancellationToken, Task<Func<Stream>>> open)
    {
        long most = book.Of(before.Account)?.LargestFile ?? 0; if (most <= 0) { Desk.Say("This calendar keeps no files."); return Task.CompletedTask; }
        var ahead = arrival; return arrival = RunAsync();
        async Task RunAsync()
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(book.Work.Life); Border? bar = null; bool over = false;
            _ = Task.Delay(250).ContinueWith(_ => { if (over || gone) return; arriving.Children.Add(bar = ReaderView.Bar(Icons.Attach, $"Attaching {name}…", false, ("Stop", stop.Cancel))); bar.Margin = new(0, 0, 0, Space.X1); Rows(); }, TaskScheduler.FromCurrentSynchronizationContext());
            try
            {
                await ahead; var from = await open(stop.Token); var taken = await Task.Run(() => UnsavedEvent.TakeAsync(book.Work, id, name, from, most, stop.Token)); if (gone) return;
                bool twin = files.Any(f => f.File.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); files.Add((UnsavedEvent.Open(book.Work, id, taken), taken)); filesTouched = true; ShowFiles(); Touch();
                if (twin) Desk.Say($"Two files named {name} are attached.", problem: true);
            }
            catch (Exception ex)
            {
                bool stopped = ex is OperationCanceledException; if (!stopped && ex is not MailException) Desk.Record(ex);
                if (!gone && !book.Work.Life.IsCancellationRequested) { if (stopped) Desk.Say(name + " was not attached."); else Block($"Could not attach {name}. {Desk.Explain(ex)}"); }
            }
            finally { over = true; if (bar != null) arriving.Children.Remove(bar); if (!gone) Rows(); }
        }
    }
    async Task ArrivedAsync() { while (!arrival.IsCompleted) await arrival; }

    // ---- Options -----------------------------------------------------------------------------------------------------

    internal IEnumerable<Control> OptionsMenu()
    {
        MenuItem Switch(string name, bool on, Action flip) => Option(name, () => { flip(); Reflect(); Touch(); }, check: on);
        bool any = false;
        if (mine && book.Able(MeetingAbility.RequestResponses, before.Account)) { any = true; yield return Switch("Request responses", asks, () => asks = !asks).Id("Option.Responses"); }
        // Some services settle this when the meeting is made. After that it isn't offered.
        if (mine && book.Able(MeetingAbility.RefuseProposals, before.Account) && (fresh || book.Able(MeetingAbility.RefuseProposalsLater, before.Account))) { any = true; yield return Switch("Allow new time proposals", offers, () => offers = !offers).Id("Option.Proposals"); }
        if (mine && book.Able(MeetingAbility.HideAttendees, before.Account)) { any = true; yield return Switch("Hide attendee list", hide, () => hide = !hide).Id("Option.Hide"); }
        if (before.Cancelled || !book.Able(MeetingAbility.Categories, before.Account)) yield break;
        if (any) yield return new Separator();
        yield return Categories(this, categories, (name, on) => { categories = [.. categories.Where(c => !c.Equals(name, StringComparison.OrdinalIgnoreCase)), .. on ? new[] { name } : []]; Reflect(); Touch(); }, null);
    }
    bool Writable => !fresh && before.Attendees.Count > 0 && book.Work.Can(Capability.Send);
    /// <summary>What an attendee needs less often than an answer.</summary>
    internal IEnumerable<Control> MoreMenu()
    {
        if (Writable) yield return Option(MessageLabel(before), () => _ = book.MessageAsync(this, before)).Id("Event.Message");
        foreach (var c in OptionsMenu()) yield return c;
    }
    /// <summary>The same categories as on messages, each with its colour.</summary>
    internal static MenuItem Categories(FrameWindow window, IReadOnlyList<string> now, Action<string, bool> set, string? why)
    {
        var group = new MenuItem { Header = "Category", IsEnabled = why == null, ToolTip = why }.Signed().Id("Option.Category"); ToolTipService.SetShowOnDisabled(group, true);
        foreach (var name in Category.Standard.Select(c => c.Name).Concat(now).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            bool on = now.Contains(name, StringComparer.OrdinalIgnoreCase); group.Items.Add(Option(name, () => set(name, !on), check: on, icon: Dot(name, Space.X3)));
        }
        group.Items.Add(new Separator());
        group.Items.Add(Option("New category…", () =>
        {
            var name = Dialog.Prompt(window, "New category", "Category name", accept: "Add", problem: t => string.IsNullOrWhiteSpace(t) ? "Enter a name." : t.Contains(',') || t.Contains(';') ? "A name can't contain a comma or semicolon." : null);
            if (name != null) set(name.Trim(), true);
        }));
        return group;
    }
    static Border Dot(string name, double size) => new() { Width = size, Height = size, CornerRadius = new(size / 2), Background = Category.Brush(name), VerticalAlignment = VerticalAlignment.Center };
    void ShowTags()
    {
        tags.Children.Clear();
        foreach (var c in categories) { var name = LabelText("", "Ink", Type.Secondary); name.Bidi(c); name.Margin = new(Space.X2, 0, Space.X4, 0); tags.Children.Add(Line(Dot(c, Space.X2 + 2), name)); }
    }
    /// <summary>What differs from an ordinary meeting, in words, because an option in a menu is easily forgotten.</summary>
    void ShowNotes()
    {
        string[] said = !mine || !Invited ? [] : [.. hide ? new[] { "The attendee list is hidden. Each person sees only you and themselves." } : [], .. !asks ? new[] { "No responses are asked for." } : [], .. !offers ? new[] { "New times can't be proposed." } : []];
        notes.Text = string.Join(" ", said); notes.Show(said.Length > 0);
    }
    internal static string MessageLabel(CalendarEvent e) => CalendarBook.Mine(e) || e.Attendees.Count > 1 ? "Message all attendees" : "Message the organiser";

    // ---- Answers -----------------------------------------------------------------------------------------------------

    bool? listed;
    /// <summary>How many said what, and on request who and when. A proposed time is always in sight, because it waits for the organiser.</summary>
    void ShowResponses()
    {
        if (!mine || before.Attendees.Count == 0 || responses == null) return;
        bool open = listed ?? before.Attendees.Any(a => a.Proposed != null); responses.Children.Clear();
        var chevron = Symbol(open ? Icons.ChevronUp : Icons.ChevronDown, "Sub", Type.Caption); chevron.Margin = new(Space.X2, 0, 0, 0);
        var head = Btn(open ? "Hide who answered" : "Show who answered", Line(LabelText(MeetingBar.Tally(before), "Ink", Type.Body), chevron), () => { listed = !open; ShowResponses(); Fit(); }).Id("Event.Responses");
        head.Named($"Responses: {MeetingBar.Tally(before)}"); head.Padding = new(Space.X2, 0, Space.X2, 0); head.Margin = new(-Space.X2 - 1, 0, 0, 0); head.MinHeight = Metric.Field; head.HorizontalAlignment = HorizontalAlignment.Left; head.ToolTip = null; responses.Children.Add(head);
        if (!open) return;
        foreach (var a in before.Attendees.OrderBy(a => a.Proposed == null).ThenBy(a => a.Status is ResponseStatus.NotResponded or ResponseStatus.None))
        {
            bool answered = a.Status is ResponseStatus.Accepted or ResponseStatus.Tentative or ResponseStatus.Declined; var mark = answered ? MeetingBar.Mark(a.Status, Type.Caption) : new TextBlock(); mark.Width = Space.X5; mark.VerticalAlignment = VerticalAlignment.Center;
            var name = LabelText("", "Ink", Type.Secondary); name.Bidi(a.Address.Display); name.ToolTip = a.Address.ToString();
            string told = answered ? CalendarBook.Done(a.Status) + (a.Answered is { } at ? ", " + Stamp(at) : "") : "Not answered"; if (a.Optional) told += ", optional"; if (a.Resource) told += ", room";
            var said = LabelText(told, "Sub", Type.Secondary); said.Margin = new(Space.X3, 0, 0, 0); var row = new DockPanel { Margin = new(0, 0, 0, Space.X1) }; row.DockIn(mark); row.DockIn(name); row.DockIn(said); row.Named($"{name.Text}, {told}"); row.Id("Event.Response"); responses.Children.Add(row);
            if (a.Proposed is not { } wish) continue;
            DateTime from = CalendarTime.In(wish.Start, book.Zone).DateTime, to = CalendarTime.In(wish.End, book.Zone).DateTime; bool taken = Start == wish.Start && End == wish.End;
            var asked = Wrapped($"Proposes {CalendarTime.Range(from, to, false, book.Today, CalendarTime.Clock24)}" + (taken ? ". Send the update to move the meeting." : ""), "Ink", Type.Secondary); asked.VerticalAlignment = VerticalAlignment.Center; var line = new WrapPanel { Margin = new(Space.X5, -Space.X1, 0, Space.X1) }; line.Children.Add(asked);
            if (!taken && book.Obstacle == null) { var use = Btn("Use this time", LabelText("Use this time", "Accent", Type.Secondary), () => { Set(CalendarTime.In(wish.Start, zone).DateTime, CalendarTime.In(wish.End, zone).DateTime); Touch(); }).Id("Event.UseTime"); use.Named($"Use the time {name.Text} proposes"); use.ToolTip = null; use.Padding = new(Space.X2, Space.X1, Space.X2, Space.X1); use.Margin = new(Space.X1, 0, 0, 0); line.Children.Add(use); }
            responses.Children.Add(line);
        }
    }
    string Stamp(DateTimeOffset at) { var t = CalendarTime.In(at, book.Zone).DateTime; return t.Date == book.Today ? CalendarTime.Clock24(t) : CalendarTime.Day(t) + ", " + CalendarTime.Clock24(t); }

    // ---- Drafts ------------------------------------------------------------------------------------------------------

    bool drafted;
    UnsavedEvent Snapshot() => new(before, Current(), scope, required.Unresolved, optional.Unresolved, book.Work.Now) { Rooms = rooms.Unresolved, Added = [.. files.Select(f => f.Kept).OfType<KeptFile>()] };
    /// <summary>Whether a new event has anything in it that wasn't there when it was opened.</summary>
    bool Entered { get { var now = Current(); return EventChanges.Between(before, now) != EventPart.None || bodyTouched || required.Unresolved.Length + optional.Unresolved.Length + rooms.Unresolved.Length > 0; } }
    /// <summary>Keeps the event on this PC as it stands, or what was changed in one that is in the calendar already. Nobody hears of it.</summary>
    internal async Task<bool> SaveDraftAsync()
    {
        if (busy) return false;
        // The last words may not have been heard of yet, and they are a change like any other.
        if (!fresh && !dirty) { if (editor != null && Ready) await editor.CatchUpAsync(); if (gone || !dirty) return true; if (busy) return false; }
        bars.Children.Clear();
        if (allDay.IsChecked != true && (!start.Take() || !end.Take())) { Block("Enter times such as 9:30 or 14:00."); return false; }
        try
        {
            await ArrivedAsync(); await ReadBodyAsync(); keep.Stop(); var now = Snapshot(); drafted = true; dirty = false; book.KeepDraft(id, now); UnsavedEvent.Forget(book.Work, id); Reflect(); return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Desk.Record(ex); dirty = true; Block("The draft could not be saved. " + Desk.Explain(ex)); return false; }
    }
    /// <summary>Lets go of the changes that were kept, and shows the event as the calendar has it.</summary>
    async Task StartOverAsync() { var (e, owner) = (before, Owner as FrameWindow ?? book.Main); book.DropDraft(id); Abandon(); if (owner != null) await book.ReopenAsync(owner, e, scope); }
    /// <summary>Closes without a question, because the draft in it was thrown away.</summary>
    internal void Abandon() { closing = true; dirty = false; if (!gone) Close(); }

    // ---- Stepping aside ----------------------------------------------------------------------------------------------

    Task working = Task.CompletedTask; bool away; long left;
    // Out of sight it has no window to bring forward any more, and whoever closes it may be somewhere else by now.
    protected override bool Returns => !away;
    /// <summary>What this change looks like until the calendar has it.</summary>
    Waiting Going(CalendarEvent next, CalendarEvent opened)
    {
        if (fresh) return new(next.Account, next.Uid, null) { Next = next with { MyResponse = next.Attendees.Count > 0 ? ResponseStatus.Organizer : ResponseStatus.None }, New = true, Draft = id };
        bool one = scope == SeriesScope.ThisOccurrence || opened.RecurrenceRule == null && next.RecurrenceRule == null; var occurrence = one ? opened.Occurrence : null;
        if (one || (EventChanges.Between(opened, next) & EventPart.Time) != 0) return new(opened.Account, opened.Uid, occurrence) { Next = next with { Occurrence = occurrence } };
        return new(opened.Account, opened.Uid, null) { Change = e => e.IsException ? e : next with { Id = e.Id, Start = e.Start, End = e.End, Occurrence = e.Occurrence, MyResponse = e.MyResponse } };
    }
    /// <summary>The change shows in the calendar already, so there is nothing to watch here while the service answers.</summary>
    internal void Leave()
    {
        if (gone || leaving || away || !IsVisible) return;
        keep.Stop(); left = Environment.TickCount64; GiveWay(); away = true; Hide();
    }
    /// <summary>Back with the reason, and with everything that was entered. False when the window is closed.</summary>
    internal bool Return(string why)
    {
        if (gone) return false;
        Block(why); if (!away) return true;
        away = false; if (!leaving) Appear(); return true;
    }
    void Appear()
    {
        if (gone) return;
        // After a while the user may be writing somewhere else. Then a notice says it and the window waits.
        bool soon = Environment.TickCount64 - left < 4000; ShowActivated = false; Show();
        if (soon) MeetingForms.Front(this); else Desk.Say($"“{caption.Text}” was not saved.", "Open", () => MeetingForms.Front(this), true);
    }
}

/// <summary>Who an invitation is passed on to, with a few words for them.</summary>
sealed class ForwardDialog : ToolDialog
{
    public sealed record Forward(IReadOnlyList<MailAddress> People, string? Comment);
    internal RecipientBox To { get; } internal TextBox Comment { get; } readonly TextBlock error = Wrapped("", "Problem", Type.Caption); internal string ErrorText => error.Text;
    bool ready, checking;
    ForwardDialog(FrameWindow owner, CalendarBook book, CalendarEvent e) : base(owner, "Forward the invitation", 520)
    {
        Put(Wrapped($"“{CalendarBook.TitleOf(e)}”, {book.When(book.Place(e), CalendarTime.Clock24)}." + (CalendarBook.Mine(e) ? "" : $" {e.Organizer.Display} is told who else is invited."), "Ink", Type.Body));
        To = new RecipientBox(owner.Desk, "To") { Account = e.Account }; To.Id("Forward.To"); To.Group = () => [To]; To.Changed += () => error.Text = ""; var label = Put(Tools.FieldLabel("To"), Space.X4); label.HorizontalAlignment = HorizontalAlignment.Left;
        Put(To, Space.X1);
        var words = Put(Tools.FieldLabel("Comment (optional)"), Space.X4); words.HorizontalAlignment = HorizontalAlignment.Left; Comment = Put(MeetingForms.Directed(MeetingForms.Lines("Comment").Id("Dialog.Comment")), Space.X1 + 2); Put(error, Space.X1 + 2);
        Button go = null!; go = Add("Forward", 0, () => { if (ready) return true; _ = CheckAsync(); return false; }, true); go.IsDefault = false; Add("Cancel", -1); Loaded += (_, _) => To.Focus(true);
        async Task CheckAsync()
        {
            if (checking) return; checking = true; long asked = Environment.TickCount64;
            try
            {
                await To.ResolveAsync();
                error.Text = To.Unresolved.Length > 0 ? $"“{To.Unresolved}” is not a person or address yet. Choose someone or enter a full address." : To.People.Count == 0 ? "Add at least one person." : string.Join(" ", To.Unseen(asked));
                if (error.Text.Length == 0) { ready = true; go.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, go)); }
            }
            finally { checking = false; }
        }
    }
    public static Forward? Ask(FrameWindow owner, CalendarBook book, CalendarEvent e)
    {
        var d = MeetingForms.Hush(new ForwardDialog(owner, book, e));
        return d.ShowDialog() != true ? null : new(d.To.People.ToList(), d.Comment.Text.Trim() is { Length: > 0 } c ? c : null);
    }
}
