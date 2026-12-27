using System.Runtime.CompilerServices;
using System.Windows.Automation;

namespace Correspo.Shell;

/// <summary>
/// Outlook's "Recall this message". It acts on copies that were already delivered inside the organisation,
/// so it has nothing to do with holding back a delayed send.
/// </summary>
public static class Recall
{
    internal const string Glyph = Icons.Undo;
    /// <summary>The last known answers, so a bar that is rebuilt appears at once with its text.</summary>
    static readonly ConditionalWeakTable<Workspace, Dictionary<MessageKey, RecallStatus>> known = [];
    internal static event Action<MessageKey>? Updated;

    internal static RecallStatus? Known(Workspace work, MessageKey key) => known.GetOrCreateValue(work).GetValueOrDefault(key);
    static void Keep(Workspace work, RecallStatus status, MessageKey key) { known.GetOrCreateValue(work)[key] = status; Updated?.Invoke(key); }
    internal static async Task<RecallStatus?> ReadAsync(Workspace work, MessageKey key)
    {
        if (work.Provider.ServiceOf(key.Account) is not IRecall service) return null;
        var status = await service.RecallStatusAsync(key, work.Life);
        // Record equality compares the list by reference, so the outcomes are compared one by one.
        if (status != null && !(Known(work, key) is { } old && old.Id == status.Id && old.Recipients.SequenceEqual(status.Recipients))) Keep(work, status, key);
        return status;
    }

    /// <summary>Progress of a recall on a sent message. Null when none was requested.
    /// Whether one was is only known after asking, so the bar stays collapsed until there is something to show.</summary>
    public static FrameworkElement? BarFor(Desk desk, MessageRow row) =>
        desk.Connected && desk.Work.Provider.ServiceOf(row.Key.Account) is IRecall && row.Header.Outgoing && !row.Key.IsLocalDraft ? new RecallBar(desk, row) : null;

    public static async Task AskAsync(FrameWindow window, MessageRow row)
    {
        var desk = window.Desk; var work = desk.Work;
        var mail = work.Provider.InfoOf(row.Key.Account).Name;
        if (desk.Obstacle(Capability.Recall, row.Key.Account) is { } why) { desk.Say(why); return; }
        if (work.Provider.ServiceOf(row.Key.Account) is not IRecall service) { desk.Say($"{mail} doesn't support recalling messages."); return; }
        await desk.Guard(async () =>
        {
            try { await RequestAsync(window, row, service); }
            // The service can recall, but won't do it for Correspo. Its own web app is the way then.
            catch (MailException ex) when (ex.Error is MailError.NotSupported or MailError.Invalid or MailError.AccessDenied)
            {
                if (await service.RecallPageAsync(row.Key, work.Life) is not { } page) throw;
                if (Dialog.Ask(window, "Recall it in Outlook on the web", ex.Message + "\n\nYou can recall it there: open the menu with the three dots above the message, then Advanced actions, then Recall message.", "Open in Outlook on the web", "Cancel") == 0) Links.Browse(window, page);
            }
        }, "The recall was not requested.");
    }

    static async Task RequestAsync(FrameWindow window, MessageRow row, IRecall service)
    {
        var desk = window.Desk; var work = desk.Work;
        if (await service.RecallObstacleAsync(row.Key, work.Life) is { } obstacle)
        {
            // A second request would do nothing. What the person needs is how the first one went.
            var first = await ReadAsync(work, row.Key);
            if (first is { ByMail: false }) new RecallDetails(window, row).ShowDialog();
            else Dialog.Tell(window, first != null ? "Recall requested" : "This message can't be recalled", obstacle);
            return;
        }
        var (inside, outside) = await SplitAsync(work, row.Header);
        var dialog = new RecallDialog(window, row, inside, outside, service);
        if (dialog.ShowDialog() != true) return;
        var status = await service.RecallAsync(row.Key, dialog.DeleteRead, work.Life);
        Keep(work, status, row.Key);
        int asked = status.Recipients.Count(r => r.Outcome != RecallOutcome.NotEligible);
        if (status.ByMail) desk.Say($"Recall requested. {work.Provider.InfoOf(row.Key.Account).Name} sends you the results by mail.");
        else desk.Say($"Recall requested for {Plural(asked, "person", "people")}. The results appear on the sent message.", "Details", () => { if (window.IsLoaded) new RecallDetails(window, row).ShowDialog(); });
    }

    /// <summary>The people a recall reaches and those it can't. Groups are opened up, because their members are the ones who got the message.</summary>
    static async Task<(List<MailAddress> Inside, List<MailAddress> Outside)> SplitAsync(Workspace work, MessageHeader h)
    {
        var account = work.AccountOf(h.Key.Account)!.Address;
        var people = new List<MailAddress>();
        foreach (var to in h.To.Concat(h.Cc).Concat(h.Bcc))
        {
            Person? group = null;
            if (work.Provider is IDirectory directory && work.Can(Capability.Directory, h.Key.Account) && Inside(to, account))
                try { group = (await directory.FindPeopleAsync(h.Key.Account, to.Address, 10, work.Life)).FirstOrDefault(p => p.Group && p.Address.Same(to.Address)); }
                catch (MailException) { /* Without the directory the group's own name is shown. */ }
            people.AddRange(group?.Members is { Count: > 0 } members ? members : [to]);
        }
        var each = people.DistinctBy(p => p.Address, StringComparer.OrdinalIgnoreCase).ToList();
        return (each.Where(p => Inside(p, account)).ToList(), each.Where(p => !Inside(p, account)).ToList());
    }
    internal static bool Inside(MailAddress person, MailAddress account) => person.Domain.Equals(account.Domain, StringComparison.OrdinalIgnoreCase);

    internal static string Summary(RecallStatus status, MailAddress account)
    {
        int Count(RecallOutcome o) => status.Recipients.Count(r => r.Outcome == o);
        int outside = status.Recipients.Count(r => r.Outcome == RecallOutcome.NotEligible && !Inside(r.Recipient, account));
        var parts = new (int N, string Text)[]
        {
            (Count(RecallOutcome.Pending), "waiting"), (Count(RecallOutcome.Recalled), "recalled"), (Count(RecallOutcome.AlreadyRead), "already read"), (Count(RecallOutcome.Failed), "failed"),
            (Count(RecallOutcome.NotEligible) - outside, "not delivered"), (outside, "outside your organisation")
        };
        return "Recall: " + string.Join(", ", parts.Where(p => p.N > 0).Select(p => $"{p.N} {p.Text}"));
    }
    internal static (string Glyph, string Color, string Text) Look(RecallOutcome outcome) => outcome switch
    {
        RecallOutcome.Pending => (Icons.Clock, "Sub", "Waiting"),
        RecallOutcome.Recalled => (Icons.Tick, "ArchiveGreen", "Recalled"),
        RecallOutcome.AlreadyRead => (Icons.Read, "Warn", "Already read"),
        RecallOutcome.Failed => ("\uE783", "Problem", "Failed"),
        _ => ("\uE738", "Sub", "Not recalled")
    };
}

/// <summary>Follows one recall for as long as it is on screen. The service only tells us that something changed, so waiting ones are also asked for.</summary>
static class RecallWatch
{
    public static void Follow(FrameworkElement view, Desk desk, MessageKey key, Action<RecallStatus> show)
    {
        var work = desk.Work; bool reading = false, again = false;
        var slow = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        async void Read()
        {
            if (reading) { again = true; return; }
            reading = true;
            try { do { again = false; if (await Recall.ReadAsync(work, key) is { } s) { show(s); slow.IsEnabled = !s.Finished && view.IsLoaded; } } while (again); }
            catch (Exception ex) when (ex is MailException or OperationCanceledException or ObjectDisposedException) { /* The last known state stays. The next change asks again. */ }
            finally { reading = false; }
        }
        void OnUpdated(MessageKey k) { if (k == key && Recall.Known(work, key) is { } s) show(s); }
        void OnChanged(string account) { if (account == key.Account) view.Dispatcher.InvokeAsync(Read, DispatcherPriority.Background); }
        slow.Tick += (_, _) => Read();
        bool on = false;
        view.Loaded += (_, _) => { if (on) return; on = true; Recall.Updated += OnUpdated; work.Provider.Changed += OnChanged; Read(); };
        void Stop() { on = false; Recall.Updated -= OnUpdated; work.Provider.Changed -= OnChanged; slow.Stop(); }
        view.Unloaded += (_, _) => Stop();
        if (view is Window window) window.Closed += (_, _) => Stop();
        if (Recall.Known(work, key) is { } now) show(now);
    }
}

sealed class RecallBar : Decorator
{
    readonly Desk desk; readonly MessageRow row; string shown = "";
    public RecallBar(Desk desk, MessageRow row)
    {
        this.desk = desk; this.row = row; Visibility = Visibility.Collapsed;
        RecallWatch.Follow(this, desk, row.Key, Fill);
    }
    void Fill(RecallStatus status)
    {
        var text = status.ByMail ? $"Recall requested {When.Long(status.Requested)}. {desk.Work.Provider.InfoOf(status.Original.Account).Name} sends you the results by mail." : Recall.Summary(status, desk.Work.AccountOf(row.Key.Account)?.Address ?? row.Header.From);
        if (text == shown) return;
        shown = text;
        var bar = ReaderView.Bar(Recall.Glyph, text, false, status.ByMail ? [] : [("Details", () => { if (Window.GetWindow(this) is FrameWindow window) new RecallDetails(window, row).ShowDialog(); })]);
        AutomationProperties.SetLiveSetting(bar.Named(text), AutomationLiveSetting.Polite); bar.Id("Recall.Bar");
        // The reader gives every line above a message its place. That place is this element's, so the bar inside brings no margin of its own.
        bar.Margin = default;
        Child = bar; Visibility = Visibility.Visible;
    }
}

/// <summary>Explains what will happen, to whom, and asks. This is the only confirmation.</summary>
sealed class RecallDialog : ToolDialog
{
    readonly RadioButton? unread, all;
    public bool DeleteRead => all?.IsChecked == true;
    public RecallDialog(FrameWindow owner, MessageRow row, IReadOnlyList<MailAddress> inside, IReadOnlyList<MailAddress> outside, IRecall service) : base(owner, "Recall this message", 520)
    {
        var title = Put(Wrapped("", "Ink", Type.Body)); title.FontWeight = FontWeights.SemiBold; title.Bidi(SubjectText.Display(row.Header.Subject) is { Length: > 0 } s ? s : "(No subject)"); title.Id("Recall.Subject");
        // Three lines of a long subject, then an ellipsis.
        title.TextWrapping = TextWrapping.Wrap; title.LineHeight = Space.X5; title.MaxHeight = Space.X5 * 3; title.TextTrimming = TextTrimming.CharacterEllipsis;
        Put(LabelText("Sent " + When.Long(row.Header.Sent), "Sub", Type.Secondary), Space.X1);
        // Only the service that keeps every mailbox knows who belongs to the organisation. Seen from elsewhere, another domain may still be part of it.
        bool sure = !service.RecallReportsByMail;
        Put(Wrapped("Correspo will ask to have this message deleted from the mailboxes of the people in your organisation who received it.", "Ink", Type.Body), Space.X4);
        if (sure || inside.Count > 0) People("In your organisation", inside, "Recall.Inside", null);
        if (outside.Count > 0) People(sure ? "Outside your organisation" : "Other addresses", outside, "Recall.Outside", sure ? "These people keep the message. A recall can't reach them." : "A recall reaches these people only if they belong to your organisation too.");
        if (!service.RecallsReadByChoice)
        {
            Put(Wrapped("Copies that were already read are deleted too, unless your organisation has turned that off.", "Ink", Type.Body), Space.X5);
            Put(Wrapped($"A recall can't take back copies that were forwarded, printed or saved. {Desk.Work.Provider.InfoOf(row.Key.Account).Name} sends you a report of the results within a few minutes.", "Sub", Type.Secondary), Space.X3);
            Add("Recall message", 1, primary: true); Add("Cancel", -1); return;
        }
        unread = Pick("Delete unread copies only", "Anyone who has opened the message keeps it.", true).Id("Recall.Unread");
        all = Pick("Delete unread and read copies", "The message is also removed for people who have already read it.", false).Id("Recall.All");
        var choices = new StackPanel(); choices.Children.Add(unread); choices.Children.Add(all); Put(choices, Space.X5);
        Put(Wrapped("A recall can't take back copies that were forwarded, printed or saved. The result for each person appears on the sent message.", "Sub", Type.Secondary), Space.X2);
        Add("Recall message", 1, primary: true); Add("Cancel", -1);
        Loaded += (_, _) => unread.Focus();
    }
    void People(string label, IReadOnlyList<MailAddress> people, string id, string? note)
    {
        Put(Tools.FieldLabel($"{label} ({people.Count})"), Space.X4);
        const int most = 12;
        var names = Wrapped(string.Join(", ", people.Take(most).Select(p => Phrases.Isolate(p.Display))) + (people.Count > most ? $" and {people.Count - most} more" : ""), "Ink", Type.Body).Id(id);
        names.ToolTip = string.Join("\n", people.Take(40)); Put(names, Space.X1);
        if (note != null) Put(Wrapped(note, "Sub", Type.Secondary), Space.X1);
    }
    static RadioButton Pick(string name, string note, bool on)
    {
        var text = new StackPanel(); text.Children.Add(Wrapped(name, "Ink", Type.Body)); var under = Wrapped(note, "Sub", Type.Secondary); under.Margin = new(0, 2, 0, 0); text.Children.Add(under);
        var pick = Tools.Radio(text, "Recall", on).Named($"{name}. {note}"); pick.Margin = new(0, 0, 0, Space.X3); return pick;
    }
}

/// <summary>What happened to each recipient's copy. Stays current while it is open.</summary>
sealed class RecallDetails : ToolDialog
{
    readonly TextBlock summary = Wrapped("", "Ink", Type.Body), when = Wrapped("", "Sub", Type.Secondary);
    readonly StackPanel list = new(); readonly MailAddress account;
    /// <summary>Room for the icon and "Already read", the longest outcome.</summary>
    const double OutcomeColumn = 124;
    internal string SummaryText => summary.Text;
    public RecallDetails(FrameWindow owner, MessageRow row) : base(owner, "Recall details", 540)
    {
        account = Desk.Work.AccountOf(row.Key.Account)?.Address ?? row.Header.From;
        var title = Put(LabelText("", "Sub", Type.Secondary)); title.Bidi(SubjectText.Display(row.Header.Subject)); title.ToolTip = row.Header.Subject;
        Put(summary, Space.X2); AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        Put(when, Space.X1);
        // Six people show at once. More scroll, so the dialog stays the same height however many received the message.
        Put(new ScrollViewer { Content = list, MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(0, 0, Space.X3, 0) }.Named("Recipients"), Space.X4);
        Add("Close", 0);
        RecallWatch.Follow(this, Desk, row.Key, Fill);
    }
    void Fill(RecallStatus status)
    {
        summary.Text = Recall.Summary(status, account);
        when.Text = $"Requested {When.Long(status.Requested)}. " + (status.Finished ? "Finished." : "This list updates as each mailbox answers.");
        list.Children.Clear();
        foreach (var r in status.Recipients)
        {
            var (glyph, color, text) = Recall.Look(r.Outcome);
            var name = LabelText("", "Ink", Type.Body); name.Bidi(r.Recipient.Display);
            var note = Wrapped(string.Join("  ·  ", new[] { r.Recipient.Name.Length > 0 ? r.Recipient.Address : null, r.Reason?.TrimEnd('.') }.OfType<string>()), "Sub", Type.Secondary); note.Margin = new(0, 2, 0, 0);
            var who = new StackPanel(); who.Children.Add(name); who.Children.Add(note);
            var icon = Symbol(glyph, color); icon.Margin = new(0, 0, Space.X2, 0);
            var outcome = Line(icon, LabelText(text, "Ink", Type.Secondary)); outcome.VerticalAlignment = VerticalAlignment.Top; outcome.Margin = new(Space.X4, 1, 0, 0); outcome.Width = OutcomeColumn;
            var line = new DockPanel { Margin = new(0, Space.X3, 0, Space.X3) }; line.DockIn(outcome, Dock.Right); line.DockIn(who);
            if (list.Children.Count > 0) list.Children.Add(Rule());
            list.Children.Add(new Border { Child = line }.Named($"{r.Recipient}: {text}. {r.Reason}").Id("Recall.Recipient"));
        }
    }
}
