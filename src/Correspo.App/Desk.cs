using System.Diagnostics;
using Correspo.Outgoing;
using Correspo.SignIn;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>A line in the status bar. The optional action is its Undo or follow-up.</summary>
/// <param name="First">A second thing to do, offered in front of the other.</param>
public sealed record Notice(string Text, string? Label = null, Action? Run = null, bool Problem = false);

/// <summary>
/// The application behind the windows: preferences, the connected mailbox, open drafts, mail actions and undo.
/// Windows never talk to a provider. They ask the desk, which acts on the exact rows it is given.
/// </summary>
public sealed partial class Desk
{
    public Settings Pref { get; private set; }
    public string Profile { get; }
    public TimeProvider Clock { get; }
    public SurfaceHost Surface { get; }
    public CompanySignatures Company { get; }
    public AccountBook Accounts { get; }
    public Registrations Registrations { get; }
    public Updates Updates { get; internal set; }
    internal SavedFiles Saved { get; }
    internal OldPlaces Places { get; }
    public Workspace Work { get; private set; } = null!;
    public bool Connected => Work != null;
    readonly string file;
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;

    public event Action? Restyled;
    public event Action? WorkspaceChanged;
    public event Action<Notice>? Noticed;
    /// <summary>Raised on the UI thread for every outbox step.</summary>
    public event Action<SendProgress>? Sending;
    public event Action? UndoChanged;
    /// <summary>Items the user is about to move or delete, so the list can select their neighbour instead of losing its place.</summary>
    public event Action<IReadOnlyList<MessageKey>>? Removing;
    /// <summary>Items the user asked to keep unread. Moving on from them must not mark them read.</summary>
    public event Action<IReadOnlyList<MessageKey>>? KeptUnread;

    public Desk(string profile, TimeProvider clock)
    {
        Profile = profile; Clock = clock; file = Path.Combine(profile, "settings.json");
        Pref = Settings.Load(file);
        Palette.Apply(Pref); DayClock.Use(Pref.Hours);
        Surface = new SurfaceHost(Path.Combine(profile, "browser"));
        Company = new(profile, clock) { Above = () => Pref.Closing }; Accounts = new(profile); Registrations = new(profile); Updates = new(clock, () => Pref.AutoUpdates, Record); Places = new(profile, Record); Saved = new(profile, clock, () => Pref.FindEmails && FileMenu.Possible, Record);
        // Correspo may lie in another folder than the last time.
        _ = Task.Run(() => { if (Pref.FindEmails) FileMenu.Put(Record); MailApp.Follow(Record); });
        Kept = new(this); Accounts.Changed += Kept.Soon; Company.Changed += Kept.Soon;
        CleanOpened();
    }
    internal KeptSettings Kept { get; }
    /// <summary>Takes over settings that came from a file, also before any mailbox is open.</summary>
    internal void Adopt(Settings next)
    {
        next.Mailbox = Pref.Mailbox; (next.W, next.H, next.Maximized, next.Places, next.OpenDrafts) = (Pref.W, Pref.H, Pref.Maximized, Pref.Places, Pref.OpenDrafts); next.PracticeSigned = Pref.PracticeSigned; next.Told = Pref.Told;
        // The practice mailbox keeps its own, which the file knows nothing of.
        foreach (var (key, sign) in Pref.Signatures.Where(s => s.Key.StartsWith(Workspace.Practice + "|", StringComparison.Ordinal))) next.Signatures.TryAdd(key, sign);
        if (!Connected) { Pref = next; SavePreferences(); Restyle(); if (Pref.FindEmails) FileMenu.Put(Record); return; }
        (Pref.AccountNames, Pref.Favourites, Pref.Welcomed, Pref.SubjectOrder, Pref.SidebarWidth, Pref.ListWidth, Pref.Collapse, Pref.AccountsHidden, Pref.FoldersOpen) = (next.AccountNames, next.Favourites, next.Welcomed, next.SubjectOrder, next.SidebarWidth, next.ListWidth, next.Collapse, next.AccountsHidden, next.FoldersOpen);
        ApplyPreferences(next);
    }

    // ---- Preferences -------------------------------------------------------------------------------------------------

    public void ApplyPreferences(Settings next)
    {
        // Window state belongs to the running session, not to the draft the preferences window edited.
        next.Places = Pref.Places; next.OpenDrafts = Pref.OpenDrafts; next.W = Pref.W; next.H = Pref.H; next.Maximized = Pref.Maximized;
        next.SidebarWidth = Pref.SidebarWidth; next.ListWidth = Pref.ListWidth; next.Collapse = Pref.Collapse; next.AccountsHidden = Pref.AccountsHidden; next.AccountNames = Pref.AccountNames; next.FoldersOpen = Pref.FoldersOpen;
        next.Mailbox = Pref.Mailbox; next.Welcomed = Pref.Welcomed; next.SubjectOrder = Pref.SubjectOrder; next.Favourites = Pref.Favourites;
        bool words = next.SuggestWords != Pref.SuggestWords, online = next.DraftsInMailbox && !Pref.DraftsInMailbox, find = next.FindEmails != Pref.FindEmails;
        Pref = next; SavePreferences(); Restyle(); Work.Copies.Limit(Pref.CopiesRoom, Pref.CopiesDays); if (find) { if (Pref.FindEmails) FileMenu.Put(Record); else { FileMenu.Remove(Record); Saved.Clear(); } } if (words) _ = SuggestedWords.ChangedAsync(this); if (online) _ = Guard(Work.Online.ReviewAsync, "Not every draft could be put into the mailbox.");
    }
    public void Restyle() { Palette.Apply(Pref); DayClock.Use(Pref.Hours); Restyled?.Invoke(); }
    internal void SystemThemeChanged() { if (Pref.Theme == "System") Restyle(); }
    /// <summary>Saves without a word to the settings file, which this is about.</summary>
    internal void Remember() { try { Pref.Save(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Record(ex); } }
    public void SavePreferences()
    {
        try { Pref.Save(file); Kept?.Soon(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Record(ex); Say("Your preferences could not be saved. " + ex.Message, problem: true); }
    }

    // ---- Notices and diagnostics -------------------------------------------------------------------------------------

    public void Say(string text, string? label = null, Action? run = null, bool problem = false)
    {
        var notice = new Notice(text, label, run, problem);
        if (ui.CheckAccess()) Noticed?.Invoke(notice); else ui.InvokeAsync(() => Noticed?.Invoke(notice));
    }
    /// <summary>What was said while something lasted is no longer true. It goes at once, unless something else has been said since.</summary>
    public void Unsay(string text) => Unsaid?.Invoke(text);
    public event Action<string>? Unsaid;
    /// <summary>How long things took. Figures only.</summary>
    internal Timings Timings => timings ??= new(Profile);
    Timings? timings;
    /// <summary>Exception type and code location only. Messages can quote correspondence, so they stay out of the log.</summary>
    public void Record(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            var log = Path.Combine(Profile, "problems.log");
            if (File.Exists(log) && new FileInfo(log).Length > 512 * 1024) File.Move(log, log + ".old", true);
            var lines = new List<string>();
            for (var e = ex; e != null; e = e.InnerException) lines.Add(e.GetType().FullName + "\n" + e.StackTrace);
            File.AppendAllText(log, $"{DateTimeOffset.Now:O}\n{string.Join("\n-- caused by\n", lines)}\n\n");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Debug.WriteLine(x.GetType()); }
    }
    /// <summary>What helps to find a fault, and nothing about the person: no address, no name, no mail, and no folder that carries the Windows name.</summary>
    public string Report()
    {
        string kind = Work is { Own: true } ? string.Join(" + ", Work.Owners.Select(a => a.Service)) : Work?.Provider.Info.Name ?? "none", log = Path.Combine(Profile, "problems.log"), last = "none";
        try { if (File.Exists(log)) last = File.ReadAllText(log) is var all && all.Length > 6000 ? "…" + all[^6000..] : all; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { last = "could not be read"; }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return $"""
            Correspo {typeof(Desk).Assembly.GetName().Version?.ToString(3)}, {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} on {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}
            {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}
            Mailbox: {kind}, {Work?.Mailbox.Status.Connection.ToString() ?? "closed"}, {Accounts.All.Count} added
            Theme {Pref.Theme}, {(Pref.Compact ? "compact" : "roomy")}

            Last errors
            {last.Replace(home, "~", StringComparison.OrdinalIgnoreCase).Trim()}
            """;
    }
    public static string Explain(Exception ex) => ex switch
    {
        MailException m => m.Message,
        OperationCanceledException => "The operation was cancelled.",
        UnauthorizedAccessException => "Windows denied access.",
        IOException io => io.Message,
        _ => "An unexpected problem occurred (" + ex.GetType().Name + ")."
    };
    /// <summary>The main window's way of saving every draft that is open. False when one couldn't be, and nothing when none is open.</summary>
    internal Func<Task<bool?>>? Keep;
    bool stumbled;
    /// <summary>After an error nobody expected: the open drafts are saved first, and then what is known is said.</summary>
    internal async Task StumbleAsync()
    {
        if (stumbled) return; stumbled = true; bool? safe = null; const string text = "Something went wrong with that action.";
        try { safe = Keep == null ? null : await Keep(); } catch (Exception ex) { Record(ex); safe = false; } finally { stumbled = false; }
        Say(safe switch { true => text + " Your drafts are saved.", false => text + " A draft is not saved yet. Correspo keeps trying.", null => text }, problem: true);
    }
    /// <summary>Runs an action and turns any failure into a notice, so nothing fails silently.</summary>
    public async Task<bool> Guard(Func<Task> action, string failed)
    {
        try { await action(); return true; }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            if (ex is not MailException) Record(ex);
            Say(failed + " " + Explain(ex), problem: true); return false;
        }
    }

    // ---- Workspace ---------------------------------------------------------------------------------------------------

    /// <summary>The mailbox that is really meant: an account is opened alone while it is the only one, and with all the others from the second on.</summary>
    public string Meant(string kind) => kind != Workspace.Together && Workspace.AccountIn(kind) == null ? kind
        : Accounts.All is var all && all.Count == 0 ? Workspace.Practice : Together.Applies(Accounts) ? Workspace.Together : kind == Workspace.Together ? Workspace.KindOf(all[0].Id) : kind;
    /// <summary>Whether this mailbox is open, with all the accounts it should have.</summary>
    public bool Holds(string kind) => Work != null && Meant(kind) is var meant && Work.Kind == meant && (meant != Workspace.Together || Work.Owners.Select(o => o.Id).SequenceEqual(Accounts.All.Select(a => a.Id)));
    Task<Workspace> OpenAsync(string kind)
    {
#if CHECKS
        if (Opening != null) return Opening(kind);
#endif
        return Task.Run(() => Workspace.OpenAsync(Profile, kind, Clock));
    }
    public async Task ConnectAsync(string kind)
    {
        kind = Meant(kind); var next = await OpenAsync(kind);
        NotTaken = await Kept.TakeInAsync(next); await SettleSignaturesAsync(next); Attach(next); Kept.Soon();
    }
    /// <summary>What of the settings that were brought back could not be stored, the last time a mailbox was opened.</summary>
    internal string? NotTaken { get; private set; }
    /// <summary>Gives this mailbox its own default signatures, from the single choice earlier versions kept for all of them.</summary>
    internal async Task SettleSignaturesAsync(Workspace work)
    {
        await SignPracticeAsync(work);
        if (Pref.NewSignature == null && Pref.ReplySignature == null) return;
        await Guard(async () =>
        {
            // Every mailbox stores its own signatures, so an old choice belongs to the one that holds it.
            var known = await work.Drafts.SignaturesAsync(work.Life); string? Mine(string? id) => known.Any(s => s.Id == id) ? id : null;
            SignatureDefaults old = new(Mine(Pref.NewSignature), Mine(Pref.ReplySignature)); if (old == new SignatureDefaults()) return;
            var rest = old;
            if (work.Kind == Workspace.Practice)
            {
                // The signature the practice mailbox came with names an employer, so it stays with that account.
                var first = Correspo.Controlled.PracticeWorld.Signatures()[0]; Pref.Signatures.TryAdd(work.Kind + "|" + first.Account, old);
                if (known.FirstOrDefault(s => s.Name == first.Name) is { } own) rest = old.Without(own.Id);
            }
            Pref.Signatures.TryAdd(work.Kind + "|", rest);
            if (old.New != null) Pref.NewSignature = null;
            if (old.Reply != null) Pref.ReplySignature = null;
            SavePreferences();
        }, "Your default signatures could not be carried over.");
    }
    /// <summary>The practice owner's mail carries signatures, so what is written there starts with one too.</summary>
    internal async Task SignPracticeAsync(Workspace work)
    {
        if (work.Kind != Workspace.Practice || Pref.PracticeSigned) return;
        await Guard(async () =>
        {
            if ((await work.Drafts.SignaturesAsync(work.Life)).Count == 0)
            {
                foreach (var (account, name, html, pictures) in Correspo.Controlled.PracticeWorld.Signatures())
                {
                    var images = new List<DraftAttachment>();
                    foreach (var p in pictures) images.Add(await work.Drafts.AttachBytesAsync(p.Name, "image/png", p.Png, true, p.ContentId, work.Life));
                    var made = new Signature(Guid.NewGuid().ToString("N"), name, html, images);
                    await work.Drafts.SaveSignatureAsync(made, work.Life);
                    Pref.Signatures.TryAdd(work.Kind + "|" + account, new(made.Id, made.Id));
                }
            }
            Pref.PracticeSigned = true; SavePreferences();
        }, "The practice signature could not be created.");
    }
    internal void Attach(Workspace next)
    {
        if (Work != null) { Work.Provider.ConnectionChanged -= OnConnection; Work.Outbox.Progress -= OnProgress; Work.Online.News -= OnDraftNews; }
        if (next.Kind == Workspace.Together) Pref.Join(next.Owners.Select(o => o.Id));
        Work = next; next.Provider.Timed += Timings.Note; Pref.Mailbox = next.Kind; next.Company = Company; next.KeepsScheduled = () => Pref.ScheduleHere; next.Online.Wanted = () => Pref.DraftsInMailbox; next.Online.Open = Writing; next.Online.News += OnDraftNews; next.SpacesParagraphs = () => Pref.ParagraphGap; next.Copies.Limit(Pref.CopiesRoom, Pref.CopiesDays); _ = SuggestedWords.OpenedAsync(this);
        undo.Clear(); readOffline.Clear(); Work.Provider.ConnectionChanged += OnConnection;
        Work.Outbox.Progress += OnProgress;
        MessageRowView.ReadOnly = !Work.Can(Capability.ChangeState);
        WorkspaceChanged?.Invoke(); UndoChanged?.Invoke();
    }
#if CHECKS
    internal Func<string, Task<Workspace>>? Opening;
#endif
    /// <summary>The main window's way of making everything safe before the present mailbox is let go. False keeps it.</summary>
    internal Func<Task<bool>>? Leave;
    bool switching, closed;
    /// <param name="between">Done while no mailbox is open, such as removing an account.</param>
    public async Task SwitchAsync(string kind, Func<Task>? between = null)
    {
        kind = Meant(kind); if (between == null && (switching || Holds(kind))) return;
        // The change of mailbox can be asked for again. What was to be done between, such as removing an account, would be forgotten without a word.
        if (switching) throw new MailException(MailError.Conflict, "Another mailbox is just being opened. Try again in a moment.");
        switching = true;
        try
        {
            var old = Work;
            if (old is { Own: true } && (between != null || kind == Workspace.Together)) { await ReopenAsync(old, kind, between); return; }
            if (between != null) await Task.Run(between);
            var next = await OpenAsync(kind);
            bool go = false;
            try { await SettleSignaturesAsync(next); go = !closed && (Leave == null || await Leave()); }
            finally { if (!go) await next.DisposeAsync(); }
            if (!go) return;
            Attach(next);
            if (old != null) await old.DisposeAsync();
            SavePreferences();
        }
        finally { switching = false; }
    }
    /// <summary>The accounts of the present mailbox lie in the same files as those of the next, so the present one is closed first. If the next can't be opened, the present one comes back.</summary>
    async Task ReopenAsync(Workspace old, string kind, Func<Task>? between)
    {
        if (closed || Leave != null && !await Leave()) return;
        await old.DisposeAsync(); Exception? trouble = null; Workspace? next = null;
        try { if (between != null) await Task.Run(between); } catch (Exception ex) { trouble = ex; }
        foreach (string k in ((string[])[kind, old.Kind, Workspace.Practice]).Distinct())
            try { next = await OpenAsync(k == old.Kind && Workspace.AccountIn(k) is { } id && Accounts.Find(id) != null ? k : Meant(k)); break; } catch (Exception ex) { trouble ??= ex; }
        if (next == null) throw trouble!;
        NotTaken = await Kept.TakeInAsync(next); await SettleSignaturesAsync(next); Attach(next); SavePreferences();
        if (trouble != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(trouble);
    }
    void OnProgress(SendProgress progress) => ui.InvokeAsync(() =>
    {
        Sending?.Invoke(progress);
        if (progress.State == DraftState.Failed)
            Say("Not sent. " + progress.Message, "Open draft", () => _ = OpenDraftAsync(progress.Draft), true);
    });
    /// <summary>Null when the mailbox supports it, otherwise the reason to show.</summary>
    /// <param name="account">The account it is for. Without one it is enough that one of them can.</param>
    public string? Obstacle(Capability need, string? account = null)
    {
        if (!Connected) return "The mailbox is still opening.";
        var info = account == null ? Work.Provider.Info : Work.Provider.InfoOf(account);
        if (info.Can(need)) return null;
        if (info.Live && !info.Can(Capability.ChangeState)) return $"{info.Name} is connected read-only, so Correspo can't change anything in it.";
        if (!info.Live) return info.Limitation ?? $"{info.Name} doesn't support this.";
        string who = info.Id == "imap" ? "This mail service" : info.Name;
        return need switch
        {
            Capability.Calendar => $"{who} shares no calendar with Correspo.", Capability.Recall => info.Id == "microsoft" ? "Microsoft offers recall only for work and school accounts, not for personal ones." : $"{who} has no way to call a sent message back.", Capability.Rules => $"{who} doesn't let Correspo manage its rules. Use its website.",
            Capability.AutomaticReplies => $"{who} doesn't let Correspo set automatic replies. Use its website.", Capability.Directory => $"{who} shares no contacts with Correspo. People you write to are still suggested.",
            Capability.SendLater => $"{who} can't keep a message until later.", _ => $"{who} doesn't support this."
        };
    }

    // ---- Undo --------------------------------------------------------------------------------------------------------

    /// <summary>One action that can be taken back. It is on the pile from the moment it begins, so Ctrl+Z never reaches past it for an older one while the mailbox is still answering.</summary>
    sealed class Step(string title, string what)
    {
        public string Title = title; public readonly string What = what;
        /// <summary>How to take it back. Null while it is running, and for good when nothing came of it.</summary>
        public Func<Task>? Revert;
        /// <summary>What the mailbox didn't do of it. It is said together with what it did, or the second notice would cover the first.</summary>
        public string? Refused;
        public bool Drafts;
        public readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    readonly List<Step> undo = [];
    public string? UndoTitle => undo.Count > 0 ? undo[^1].Title : null;
    /// <summary>Changes the mailbox hasn't answered yet.</summary>
    internal Task Unanswered => Task.WhenAll([.. undo.Select(s => s.Done.Task), .. takingBack]);
    /// <summary>What is being taken back at this moment. It isn't on the pile any more, and Correspo doesn't close over it.</summary>
    readonly List<Task> takingBack = [];
    /// <summary>Runs an action that can be taken back. It becomes a step only by <see cref="Offer"/>.</summary>
    async Task<bool> StepAsync(string title, IReadOnlyList<MessageRow>? rows, Func<Step, Task> run, string failed)
    {
        var step = new Step(title, rows is [var one] ? $" “{SubjectText.Display(one.Header.Subject)}”" : rows is { Count: > 1 } ? $" ({rows.Count} messages)" : ""); undo.Add(step); UndoChanged?.Invoke();
        try { return await Guard(() => run(step), failed); }
        finally { if (step.Revert == null && undo.Remove(step)) UndoChanged?.Invoke(); step.Done.TrySetResult(); }
    }
    void Offer(Step step, string text, string title, Func<Task> revert)
    {
        step.Title = title; step.Revert = revert;
        // Somebody is waiting to take it back already.
        if (!undo.Contains(step)) return;
        UndoChanged?.Invoke();
        Say(step.Refused is { } no ? $"{text}. {no}" : text, "Undo", () => _ = UndoAsync(step), problem: step.Refused != null);
    }
    public Task UndoAsync() => UndoAsync(null);
    async Task UndoAsync(Step? which)
    {
        var task = TakeBackAsync(which); takingBack.Add(task);
        try { await task; } finally { takingBack.Remove(task); }
    }
    async Task TakeBackAsync(Step? which)
    {
        if ((which ?? undo.LastOrDefault()) is not { } step || !undo.Remove(step)) { Say("There is nothing to undo."); return; }
        UndoChanged?.Invoke(); var work = Work;
        if (await Task.WhenAny(step.Done.Task, Task.Delay(500)) != step.Done.Task) { Say("It is taken back as soon as the mailbox has answered."); await step.Done.Task; }
        // Nothing came of it, and that has been said.
        if (step.Revert == null || work != Work) return;
        int before = refused;
        if (await Guard(step.Revert, "Undo did not finish.") && refused == before) { Say($"Undone: {char.ToLowerInvariant(step.Title[0])}{step.Title[1..]}{step.What}"); return; }
        // Without a connection it can be tried again later.
        if (work == Work && work.Provider.Connection != Connection.Online) { undo.Add(step); UndoChanged?.Invoke(); }
    }
    /// <summary>The last thing done was throwing a draft away.</summary>
    internal bool UndoesDraft => undo is [.., { Drafts: true }];
    /// <summary>Changes the mailbox didn't make. Undo reads it, so it never claims what didn't happen.</summary>
    int refused;

    // ---- Mail actions ------------------------------------------------------------------------------------------------

    /// <summary>A row and its copies in the same account. A copy in another mailbox stays as it is, because colleagues may be using it.</summary>
    static List<MessageKey> Keys(IEnumerable<MessageRow> rows) => rows.SelectMany(r => (r.Copies ?? []).Where(k => k.Account == r.Key.Account).Prepend(r.Key)).Where(k => !k.IsLocalDraft).Distinct().ToList();
    /// <param name="step">The action this belongs to. Did it do some of it, then what it didn't do is said with its own notice.</param>
    /// <param name="quiet">Correspo does it by itself, so nobody is told when it doesn't work.</param>
    async Task<List<ItemResult>> ApplyAsync(IEnumerable<MailChange> changes, string failed, Step? step = null, bool quiet = false)
    {
        var done = new List<ItemResult>(); var bad = new List<ItemResult>();
        foreach (var change in changes.Where(c => c.Items.Count > 0))
            foreach (var r in await Work.Mailbox.ApplyAsync(change, Work.Life)) (r.Ok ? done : bad).Add(r);
        refused += bad.Count;
        if (bad.Count == 0 || quiet) return done;
        // What was written for fetching mail promises another try. A change isn't tried again.
        string why = bad[0].Error == MailError.Offline ? $"{Work.Provider.InfoOf(bad[0].Key.Account).Name} can't be reached. Try it again when the connection is back." : bad[0].Message ?? "";
        string part = $"{bad.Count} of {Plural(done.Count + bad.Count, "message")} did not change. {why}";
        if (step != null && done.Count > 0) step.Refused = part; else Say($"{failed} {part}", problem: true);
        return done;
    }
    bool Allowed(Capability need) { if (Obstacle(need) is not { } why) return true; Say(why); return false; }

    public async Task SetUnreadAsync(IReadOnlyList<MessageRow> rows, bool unread, bool quiet = false)
    {
        if (quiet ? !Work.Can(Capability.ChangeState) : !Allowed(Capability.ChangeState)) return;
        // What is marked by hand is meant. One that was read on the way isn't marked as read again afterwards.
        if (unread && !quiet) { KeptUnread?.Invoke(Keys(rows)); readOffline.RemoveAll(r => rows.Any(k => k.Key == r.Key)); }
        var keys = Keys(rows.Where(r => r.Header.Unread != unread));
        if (keys.Count == 0) return;
        if (quiet) { await Guard(() => RunAsync(null), "Could not change the read state."); return; }
        await StepAsync(unread ? "Mark unread" : "Mark read", rows, RunAsync, "Could not change the read state.");
        async Task RunAsync(Step? step)
        {
            var done = (await ApplyAsync([new MailChange.SetUnread(keys, unread)], "Read state.", step, quiet)).Select(r => r.NewKey ?? r.Key).ToList();
            // Read on the way, without a connection: it is said to the mailbox as soon as there is one.
            if (quiet && !unread && done.Count < keys.Count && Work.Provider.Connection != Connection.Online) readOffline.AddRange(rows.Where(r => keys.Contains(r.Key) && !done.Contains(r.Key)));
            if (!unread && Pref.ReadReceipts == ReadReceipts.Always)
                foreach (var row in rows.Where(r => r.Header.ReadReceiptRequested && done.Contains(r.Key))) await AnswerReceiptAsync(row, true, true);
            if (step != null && done.Count > 0)
                Offer(step, $"Marked {(unread ? "unread" : "read")}", step.Title, () => { if (!unread) KeptUnread?.Invoke(done); return ApplyAsync([new MailChange.SetUnread(done, !unread)], "Undo."); });
        }
    }
    readonly List<MessageRow> readOffline = [];
    void OnConnection(Connection now) => ui.InvokeAsync(() =>
    {
        if (now != Connection.Online || readOffline.Count == 0) return;
        var rows = readOffline.ToArray(); readOffline.Clear(); _ = SetUnreadAsync(rows, false, true);
    });
    /// <summary>The one place a read receipt is sent from. Another copy of the same message is settled without a second one.</summary>
    public async Task AnswerReceiptAsync(MessageRow row, bool send, bool quiet = false)
    {
        if (Work.Folder(row.Key.Account, FolderKind.Junk)?.Id == row.Header.FolderId && quiet || !(quiet ? Work.Can(Capability.ChangeState) : Allowed(Capability.ChangeState))) return;
        await Guard(async () =>
        {
            var done = await ApplyAsync([new MailChange.AnswerReceipt([row.Key], send), new MailChange.AnswerReceipt([.. Keys([row]).Where(k => k != row.Key)], false)], "Read receipt.");
            if (!quiet && done.Any(r => r.Key == row.Key)) Say(send ? "Read receipt sent" : "No read receipt will be sent");
        }, "Could not answer the request for a read receipt.");
    }
    public async Task SetFlagAsync(IReadOnlyList<MessageRow> rows, FollowUp flag)
    {
        if (!Allowed(Capability.ChangeState)) return;
        var before = rows.Where(r => !r.Key.IsLocalDraft && r.Header.Flag != flag).ToDictionary(r => r.Key, r => r.Header.Flag);
        if (before.Count == 0) return;
        await StepAsync("Flag", rows, async step =>
        {
            var done = await ApplyAsync([new MailChange.SetFlag(before.Keys.ToList(), flag)], "Flag.", step);
            if (done.Count == 0) return;
            string what = flag.State switch { FlagState.None => "Flag cleared", FlagState.Complete => "Marked complete", _ => flag.Due is { } due ? "Flagged for " + due.ToLocalTime().ToString("ddd d MMM") : "Flagged" };
            Offer(step, what, what, () => ApplyAsync(done.GroupBy(r => before[r.Key]).Select(g => new MailChange.SetFlag(g.Select(r => r.NewKey ?? r.Key).ToList(), g.Key)), "Undo."));
        }, "Could not change the flag.");
    }
    public async Task SetCategoriesAsync(IReadOnlyList<MessageRow> rows, string category, bool on)
    {
        if (!Allowed(Capability.ChangeState)) return;
        var before = rows.Where(r => !r.Key.IsLocalDraft).ToDictionary(r => r.Key, r => r.Header.Categories);
        MailChange Change(MessageKey key, IReadOnlyList<string> was, IReadOnlyList<string> value) => new MailChange.SetCategories([key], value, was);
        IReadOnlyList<string> Next(IReadOnlyList<string> now) => on ? now.Append(category).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : now.Where(c => !c.Equals(category, StringComparison.OrdinalIgnoreCase)).ToList();
        await StepAsync("Categorise", rows, async step =>
        {
            var done = await ApplyAsync(before.Where(b => !Next(b.Value).SequenceEqual(b.Value)).Select(b => Change(b.Key, b.Value, Next(b.Value))).ToList(), "Categories.", step);
            if (done.Count > 0) Offer(step, on ? $"Categorised as {category}" : $"Removed {category}", "Categorise", () => ApplyAsync(done.Select(r => Change(r.NewKey ?? r.Key, Next(before[r.Key]), before[r.Key])), "Undo."));
        }, "Could not change categories.");
    }

    public Task MoveAsync(IReadOnlyList<MessageRow> rows, FolderKind kind, string verb) => MoveAsync(rows, account => Work.Folder(account, kind), verb, "its mailbox has no such folder");
    public Task MoveAsync(IReadOnlyList<MessageRow> rows, MailFolder folder) => MoveAsync(rows, account => account == folder.Account ? folder : null, "Moved to " + folder.Name);
    async Task MoveAsync(IReadOnlyList<MessageRow> rows, Func<string, MailFolder?> target, string verb, string why = "the folder belongs to another account")
    {
        if (!Allowed(Capability.Move)) return;
        await StepAsync(verb, rows, async step =>
        {
            var origin = new Dictionary<MessageKey, string>(); var heads = new Dictionary<MessageKey, MessageHeader>(); int skipped = 0;
            foreach (var key in Keys(rows))
            {
                if (target(key.Account) == null) { skipped++; continue; }
                if (await Work.Mailbox.HeaderAsync(key, Work.Life) is { } h && h.FolderId != target(key.Account)!.Id) { origin[key] = h.FolderId; heads[key] = h; }
            }
            string note = skipped > 0 ? $"{Plural(skipped, "message")} stayed in place, because {why}" : "";
            if (skipped > 0) Say(note, problem: true);
            else if (origin.Count == 0) { Say($"{(rows.Count == 1 ? "This message is" : "These messages are")} already there, or no longer in the mailbox."); return; }
            Removing?.Invoke(origin.Keys.ToList());
            var done = await ApplyAsync(origin.Keys.GroupBy(k => k.Account).Select(g => new MailChange.Move(g.ToList(), target(g.Key)!.Id)), "Move.", step);
            if (done.Count == 0) return;
            if (done.Where(r => target(r.Key.Account)!.Kind == FolderKind.Deleted).Select(r => (heads[r.Key], origin[r.Key])).ToList() is { Count: > 0 } gone) await Places.NoteAsync(gone);
            var back = done.GroupBy(r => (r.Key.Account, Folder: origin[r.Key])).Select(g => new MailChange.Move(g.Select(r => r.NewKey ?? r.Key).ToList(), g.Key.Folder)).ToList();
            var moved = done.Select(r => r.Key).ToHashSet(); var shown = rows.Where(r => moved.Contains(r.Key)).ToList(); int extra = done.Count - shown.Count;
            var elsewhere = shown.SelectMany(r => (r.Copies ?? []).Where(k => k.Account != r.Key.Account)).ToList();
            if (note.Length > 0) note = ". " + note;
            if (elsewhere.Count > 0) note += $". {(elsewhere.Count == 1 ? "A copy stays" : "Copies stay")} in {string.Join(" and ", elsewhere.Select(k => Work.AccountOf(k.Account)?.Name ?? k.Account).Distinct())}";
            Offer(step, (shown.Count > 1 ? $"{verb} ({shown.Count} messages)" : verb) + (extra > 0 ? ", including the matching copy" : "") + note, verb, () => ApplyAsync(back, "Undo."));
        }, "Could not move the message.");
    }
    /// <summary>Whether an email lies in Deleted Items, or in a folder that was deleted with everything in it.</summary>
    public bool Deleted(MessageHeader h)
    {
        var at = Work.Mailbox.Folders.FirstOrDefault(f => f.Account == h.Key.Account && f.Id == h.FolderId);
        for (int i = 0; at != null && i < 30; i++) { if (at.Kind == FolderKind.Deleted) return true; var up = at.ParentId; at = up == null ? null : Work.Mailbox.Folders.FirstOrDefault(f => f.Account == h.Key.Account && f.Id == up); }
        return false;
    }
    /// <summary>Takes emails out of Deleted Items: into the folder Correspo deleted them from. Of the others nobody knows it, so they go where such mail usually lies.</summary>
    public async Task BringBackAsync(IReadOnlyList<MessageRow> rows)
    {
        if (!Allowed(Capability.Move)) return;
        await StepAsync("Brought back", rows, async step =>
        {
            var before = await Places.LookAsync(); var ways = new Dictionary<MessageKey, (string From, MailFolder To)>();
            foreach (var key in Keys(rows))
            {
                if (await Work.Mailbox.HeaderAsync(key, Work.Life) is not { } h || !Deleted(h)) continue;
                var home = before(h) is { } known ? Work.Mailbox.Folders.FirstOrDefault(f => f.Account == key.Account && f.Id == known && !Deleted(h with { FolderId = known })) : null;
                if ((home ?? Work.Folder(key.Account, h.Draft ? FolderKind.Drafts : h.Outgoing ? FolderKind.Sent : FolderKind.Inbox)) is { } to) ways[key] = (h.FolderId, to);
            }
            if (ways.Count == 0) { Say($"{(rows.Count == 1 ? "This message isn't" : "These messages aren't")} in Deleted Items any more."); return; }
            Removing?.Invoke([.. ways.Keys]);
            var done = await ApplyAsync(ways.GroupBy(w => (w.Key.Account, w.Value.To.Id)).Select(g => new MailChange.Move([.. g.Select(w => w.Key)], g.Key.Id)).ToList(), "Bring back.", step);
            if (done.Count == 0) return;
            var back = done.GroupBy(r => (r.Key.Account, ways[r.Key].From)).Select(g => new MailChange.Move([.. g.Select(r => r.NewKey ?? r.Key)], g.Key.From)).ToList();
            var moved = done.Select(r => r.Key).ToHashSet(); int shown = rows.Count(r => moved.Contains(r.Key)); var names = done.Select(r => ways[r.Key].To.Name).Distinct().ToList();
            Offer(step, $"{(shown > 1 ? $"{shown} messages brought" : "Brought")} back to {(names.Count > 3 ? $"{names.Count} folders" : string.Join(" and ", names))}", "Brought back", () => ApplyAsync(back, "Undo."));
        }, "Could not bring the message back.");
    }
    public async Task CopyAsync(IReadOnlyList<MessageRow> rows, MailFolder folder)
    {
        if (!Allowed(Capability.Move)) return;
        var keys = rows.Select(r => r.Key).Where(k => k.Account == folder.Account && !k.IsLocalDraft).ToList();
        if (keys.Count == 0) { Say("Messages can only be copied within their own account.", problem: true); return; }
        await Guard(async () => { if ((await ApplyAsync([new MailChange.Copy(keys, folder.Id)], "Copy.")).Count > 0) Say("Copied to " + folder.Name); }, "Could not copy the message.");
    }
    public async Task DeleteAsync(FrameWindow owner, IReadOnlyList<MessageRow> rows, bool permanent)
    {
        var drafts = rows.Where(r => r.Key.IsLocalDraft).ToList();
        if (drafts.Count > 0) Removing?.Invoke(drafts.Select(d => d.Key).ToList());
        foreach (var d in drafts) await DiscardAsync(d.Key.DraftId);
        rows = rows.Where(r => !r.Key.IsLocalDraft).ToList();
        if (rows.Count == 0 || !Allowed(Capability.Delete)) return;
        var gone = permanent ? rows : rows.Where(r => Work.Folder(r.Key.Account, FolderKind.Deleted)?.Id == r.Header.FolderId).ToList();
        if (gone.Count > 0)
        {
            string text = gone.Count == 1 ? $"“{SubjectText.Display(gone[0].Header.Subject)}” will be deleted permanently. This can't be undone." : $"{gone.Count} messages will be deleted permanently. This can't be undone.";
            if (!Pref.ConfirmPermanentDelete || Dialog.Warn(owner, "Delete permanently?", text, "Delete", "Cancel") == 0)
                await Guard(async () =>
                {
                    // One that was brought back in the meantime isn't deleted for good because it used to lie here. Where the mailbox can tell, it also looks where each one lies now, because another device may have moved it a moment ago.
                    var still = new List<MessageRow>(); foreach (var r in gone) if ((await Work.Mailbox.HeaderAsync(r.Key, Work.Life))?.FolderId == r.Header.FolderId) still.Add(r);
                    if (still.Count < gone.Count) { Say(gone.Count == 1 ? "This message was moved in the meantime, so it was not deleted." : $"{Plural(gone.Count - still.Count, "message")} moved in the meantime, so nothing was deleted. Choose them again.", problem: true); return; }
                    Removing?.Invoke(gone.Select(r => r.Key).ToList()); var done = await ApplyAsync([new MailChange.Purge(gone.Select(r => r.Key).ToList(), gone.ToDictionary(r => r.Key, r => r.Header.FolderId))], "Delete."); if (done.Count > 0) Say($"{Plural(done.Count, "message")} deleted permanently");
                }, "Could not delete the message.");
        }
        var rest = rows.Except(gone).ToList();
        if (rest.Count > 0) await MoveAsync(rest, FolderKind.Deleted, "Moved to Deleted Items");
    }

    /// <summary>Deletes exactly what this folder lists now. Mail that arrives while the question is open stays.</summary>
    public async Task EmptyAsync(FrameWindow owner, MailFolder folder)
    {
        if (!Allowed(Capability.Delete)) return;
        await Guard(async () =>
        {
            var keys = await KeysInAsync(folder); if (keys.Count == 0) { Say(folder.Name + " is already empty."); return; }
            string whose = Work.Mailbox.Accounts.Count > 1 ? $" of {Work.AccountOf(folder.Account)?.Address.Address}" : "";
            if (Dialog.Warn(owner, $"Empty {folder.Name}?", $"{Plural(keys.Count, "message")} in {folder.Name}{whose} will be deleted permanently. This can't be undone.", "Delete", "Cancel") != 0) return;
            // What was taken out of the folder while the question was open stays too.
            keys = keys.Intersect(await KeysInAsync(folder)).ToList(); if (keys.Count == 0) { Say(folder.Name + " is already empty."); return; }
            Removing?.Invoke(keys);
            if ((await ApplyAsync([new MailChange.Purge(keys, keys.ToDictionary(k => k, _ => folder.Id))], "Empty folder.")).Count == keys.Count) Say($"{Plural(keys.Count, "message")} deleted permanently");
        }, "Could not empty the folder.");
    }
    async Task<List<MessageKey>> KeysInAsync(MailFolder folder) => (await Work.Mailbox.ListAsync(ListScope.Folder(folder.Account, folder.Id), BoxFilter.All, Work.Life)).Rows.Select(r => r.Key).Where(k => !k.IsLocalDraft).ToList();
    /// <summary>Deletes a folder the user made. Its messages go to Deleted Items, and Undo rebuilds the folder with everything in its place.</summary>
    public async Task DeleteFolderAsync(FrameWindow owner, MailFolder folder)
    {
        if (!Allowed(Capability.ManageFolders)) return;
        await StepAsync("Delete folder", null, async step =>
        {
            List<MailFolder> tree = [folder]; for (int i = 0; i < tree.Count; i++) tree.AddRange(Work.Mailbox.Folders.Where(f => f.Account == folder.Account && f.ParentId == tree[i].Id));
            var mail = new Dictionary<string, List<MessageKey>>(); foreach (var f in tree) mail[f.Id] = await KeysInAsync(f);
            var service = Work.Can(Capability.Rules) ? Work.Provider as IMailRules : null;
            bool Files(string? id) => id != null && mail.ContainsKey(id);
            var rules = service == null ? [] : (await service.RulesAsync(folder.Account, Work.Life)).Where(r => r.Enabled && (Files(r.Then.MoveTo) || Files(r.Then.CopyTo))).ToList();
            int count = mail.Values.Sum(k => k.Count);
            string text = $"“{folder.Name}”{(tree.Count > 1 ? $" and its {Plural(tree.Count - 1, "subfolder")}" : "")} will be deleted. {(count == 0 ? "There are no messages in it." : $"{Plural(count, "message")} will move to Deleted Items.")}" +
                (rules.Count > 0 ? $" {Plural(rules.Count, "rule")} that {(rules.Count == 1 ? "files" : "file")} mail there will be switched off." : "");
            if (Dialog.Warn(owner, "Delete this folder?", text, "Delete", "Cancel") != 0) return;
            // Mail that arrived while the question was open goes along, so Undo has to know it.
            foreach (var f in tree) mail[f.Id] = await KeysInAsync(f);
            await Work.Provider.DeleteFolderAsync(folder.Account, folder.Id, Work.Life); await Work.Mailbox.SyncAsync(Work.Life);
            var pins = Pref.Favourites.GetValueOrDefault(Work.Kind) ?? []; string Pin(string id) => folder.Account + "|" + id;
            var pinned = tree.Where(f => pins.Remove(Pin(f.Id))).Select(f => f.Id).ToList(); if (pinned.Count > 0) SavePreferences();
            Offer(step, $"Folder {folder.Name} deleted", "Delete folder", async () =>
            {
                // A folder that is already there again, from a first attempt or made by hand, is used as it is.
                var again = new Dictionary<string, string>(); var there = await Work.Provider.FoldersAsync(folder.Account, Work.Life);
                foreach (var f in tree)
                {
                    string? parent = f.ParentId is { } p ? again.GetValueOrDefault(p, p) : null;
                    again[f.Id] = there.FirstOrDefault(x => x.Kind == FolderKind.Other && x.ParentId == parent && x.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase))?.Id ?? (await Work.Provider.CreateFolderAsync(f.Account, parent, f.Name, Work.Life)).Id;
                }
                pins.AddRange(pinned.Select(id => Pin(again[id])).Except(pins).ToList()); if (pinned.Count > 0) SavePreferences();
                await Work.Mailbox.SyncAsync(Work.Life);
                await ApplyAsync(mail.Select(m => new MailChange.Move(m.Value, again[m.Key])).ToList(), "Undo.");
                string? Now(string? id) => id == null ? null : again.GetValueOrDefault(id, id);
                // A rule that was deleted, switched on or pointed elsewhere since then keeps the user's newer choice.
                foreach (var r in rules.Count == 0 ? [] : await service!.RulesAsync(folder.Account, Work.Life))
                    if (!r.Enabled && rules.Any(x => x.Id == r.Id && x.Then.MoveTo == r.Then.MoveTo && x.Then.CopyTo == r.Then.CopyTo))
                        await service!.SaveRuleAsync(folder.Account, r with { Enabled = true, Then = r.Then with { MoveTo = Now(r.Then.MoveTo), CopyTo = Now(r.Then.CopyTo) } }, Work.Life);
            });
        }, "Could not delete the folder.");
    }

    // ---- Drafts ------------------------------------------------------------------------------------------------------

    /// <summary>Every window showing a message or a draft, except the main one.</summary>
    public List<FrameWindow> Windows { get; } = [];
    /// <summary>The main window's way of bringing a draft into its right pane.</summary>
    internal Func<Guid, bool>? ShowInline;
    /// <summary>The draft as it is being written in the main window, if it is.</summary>
    internal Func<Guid, ComposeView?>? Inline;
    /// <summary>A draft was thrown away, so nothing may keep it open.</summary>
    internal event Action<Guid>? Discarded;
    public DraftWindow ComposeWindow(Guid draft)
    {
        if (Windows.OfType<DraftWindow>().FirstOrDefault(w => w.Draft == draft) is { } open) { open.Activate(); return open; }
        var window = new DraftWindow(this, draft); window.Show(); return window;
    }
    public Task OpenDraftAsync(Guid id)
    {
        if (Windows.OfType<DraftWindow>().FirstOrDefault(w => w.Draft == id) is { } open) open.Activate();
        else if (ShowInline?.Invoke(id) != true) ComposeWindow(id);
        return Task.CompletedTask;
    }
    /// <summary>Goes on with a draft that lies in the mailbox. From then on it is a draft of this PC too.</summary>
    /// <returns>Its number here, or null when it can only be read.</returns>
    public async Task<Guid?> ContinueAsync(MessageRow row)
    {
        Guid? id = null; var work = Work;
        await Guard(async () => { if (await Task.Run(() => work.Online.ContinueAsync(row.Header, work.Life)) is { } draft && work == Work) id = draft.Id; }, "This draft could not be opened for writing.");
        return id;
    }
    /// <summary>Opens a draft for writing, wherever it was begun. False when it isn't a draft or can only be read.</summary>
    public async Task<bool> WriteOnAsync(MessageRow row)
    {
        if (row.Key.IsLocalDraft) { await OpenDraftAsync(row.Key.DraftId); return true; }
        if (!Writable(row) || await ContinueAsync(row) is not { } id) return false;
        await OpenDraftAsync(id); return true;
    }
    internal bool Writable(MessageRow row) => row.Header is { Draft: true, Kind: ItemKind.Mail } && !row.Key.IsLocalDraft && Connected && Work.Online.Holds(row.Key.Account) && Work.Can(Capability.Send, row.Key.Account);
    /// <summary>Asked from any thread, so it only looks at a list that is replaced as a whole.</summary>
    bool Writing(Guid id) => writing.Contains(id);
    volatile IReadOnlySet<Guid> writing = new HashSet<Guid>();
    /// <summary>A draft is open from now on, or was closed.</summary>
    internal void Writes(Guid id, bool open) { var next = writing.ToHashSet(); if (open ? next.Add(id) : next.Remove(id)) writing = next; if (!open && Connected) Work.Online.Closed(id); }
    internal event Action<DraftNews>? DraftTold;
    /// <summary>Every way of sending asks this first. An email that another device has sent already would reach people twice.</summary>
    internal async Task<bool> StillToSendAsync(FrameWindow owner, Workspace work, Guid draft)
    {
        bool sent; switch (await work.Online.FateAsync(draft, TimeSpan.FromSeconds(4))) { case DraftFate.Sent: sent = true; break; case DraftFate.Gone: sent = false; break; default: return true; }
        if (Dialog.Ask(owner, sent ? "Already sent from another device" : "No longer in your mailbox", (sent ? "This email has been sent from your phone or another computer. " : "This draft has disappeared from your mailbox. It may have been sent from your phone or another computer. ") + "If you send it here as well, people get it twice.", "Don't send", sent ? "Send it again" : "Send it all the same") != 1) return false;
        await work.Online.ReleaseAsync(draft); return true;
    }
    void OnDraftNews(DraftNews news) => ui.InvokeAsync(() =>
    {
        string what = news.Subject.Trim().Length > 0 ? $"“{(news.Subject.Trim().Length > 60 ? news.Subject.Trim()[..59] + "…" : news.Subject.Trim())}”" : "A draft without a subject";
        // A draft that is open says it itself, for as long as it takes to be read.
        DraftTold?.Invoke(news); if (news.Turn is not (DraftTurn.Vanished or DraftTurn.Parted) && Writing(news.Draft)) return;
        if (news.Turn == DraftTurn.Both) Say(what + " was also changed on another device. Your version from this PC is the draft now, and the other one is in Deleted Items.");
        // One that waits for its time is held back when that comes, unless the mail service has it already.
        else if (news.Turn == DraftTurn.Sent) Say(what + " was sent from another device. " + (Work?.Outbox.Pending.Any(p => p.Draft == news.Draft) == true ? "It is also scheduled here, so take that back if once is enough." : "What you wrote here is still a draft."));
        else if (news.Turn == DraftTurn.Deleted) Say(what + " was deleted on another device. What you wrote here is still a draft.");
        else if (news.Turn == DraftTurn.Missing) Say(what + " is no longer in your mailbox. It may have been sent from another device. What you wrote here is still a draft.");
        else if (news.Turn == DraftTurn.Parted) Say(what + " had other words on another device. That version is in Deleted Items.");
        else Say(what + " is no longer in your mailbox. It was changed, sent or deleted on another device.", "Keep it here", () => _ = Guard(async () => { if (await Work.Drafts.RestoreAsync(news.Draft, Work.Life) is { } d) await OpenDraftAsync(d.Id); }, "Could not bring the draft back."));
    });
    /// <summary>Plans a message from the exact row given and opens it in the window that asked.</summary>
    public async Task<Draft?> ComposeAsync(FrameWindow window, ComposeMode mode, MessageRow? source, string? account = null, Identity? from = null, Func<Draft, Task<Draft>>? adjust = null)
    {
        Draft? draft = null; var work = Work;
        // Large files that go along take a moment to fetch. A second press meanwhile means the same answer.
        if (source != null && !preparing.Add((mode, source.Key))) return null;
        await Guard(async () =>
        {
            if (work.Primary == null) Say("One moment, your account is still being opened.");
            var known = await work.OwnAsync(); var owner = (source != null ? work.AccountOf(source.Key.Account) : account != null ? work.AccountOf(account) : null) ?? known; if (owner.Part) owner = Account.OwnerOf(work.Mailbox.Accounts, owner) ?? owner; // nobody writes from an archive
            // Written for a shared mailbox, a message signs the way that mailbox does.
            from ??= Correspo.Outgoing.ReplyPlanner.Sender(mode, source?.Header, owner);
            draft = await work.Planner.PlanAsync(mode, source?.Header, owner, from, Signed(work, from.SharedMailbox ?? owner.Id).For(mode), work.Life);
            if (adjust != null) draft = await adjust(draft);
            draft = await work.Drafts.SaveAsync(draft, work.Life); Begun.Add(draft.Id);
            // Another mailbox was opened in the meantime. The draft stays with the one it was asked for in.
            if (work == Work) window.OpenDraft(draft); else draft = null;
        }, mode == ComposeMode.New ? "Could not start a new message." : mode == ComposeMode.Resend ? "Could not prepare the message, so nothing was opened." : "Could not prepare the reply, so nothing was opened.");
        if (source != null) preparing.Remove((mode, source.Key));
        return draft;
    }
    readonly HashSet<(ComposeMode, MessageKey)> preparing = [];
    /// <summary>Drafts begun here since Correspo was opened. Closed again without a word written, they were never wanted.</summary>
    internal readonly HashSet<Guid> Begun = [];
    /// <summary>The signatures messages from this account start with.</summary>
    public SignatureDefaults Signed(Workspace work, string account) => Company.Defaults(Pref, work.Kind, work.AccountOf(account));
    /// <summary>Throws a draft away wherever it is open. Its last words are saved first, so Undo brings all of it back.</summary>
    /// <param name="from">The mailbox the draft belongs to, when the question may be older than the present one.</param>
    public async Task DiscardAsync(Guid id, Workspace? from = null)
    {
        if (from != null && from != Work) { Say("This draft belongs to the other mailbox. Open that one to discard it."); return; }
        await StepAsync("Discard draft", null, async step =>
        {
            if ((Windows.OfType<DraftWindow>().FirstOrDefault(w => w.Draft == id)?.Compose ?? Inline?.Invoke(id)) is { } view) await view.DiscardAsync(async last => await RemoveAsync(id = last));
            else await RemoveAsync(id);
            async Task RemoveAsync(Guid id)
            {
                // A message waiting in the Outbox is taken back first. Otherwise it could still leave after it was thrown away.
                if (await Work.Drafts.GetAsync(id, Work.Life) is { State: not DraftState.Editing } && !await Work.Outbox.CancelAsync(id, Work.Life))
                    throw new MailException(MailError.Conflict, "This message is already on its way.");
                await Work.Drafts.DiscardAsync(id, Work.Life);
            }
            Discarded?.Invoke(id);
            step.Drafts = true;
            Offer(step, "Draft discarded", "Discard draft", async () => { if (await Work.Drafts.RestoreAsync(id, Work.Life) is { } d) await OpenDraftAsync(d.Id); });
        }, "Could not discard the draft.");
    }

    // ---- Files opened from messages ----------------------------------------------------------------------------------

    string Opened => Path.Combine(Profile, "opened");
    /// <summary>Private copies that a crash can leave behind: opened and dropped files, browser crash reports and unfinished Outlook exports.</summary>
    void CleanOpened()
    {
        string browser = Path.Combine(Profile, "browser");
        CleanCopies(Opened, DateTime.UtcNow.AddDays(-KeptCopies));
        foreach (var folder in new[] { Path.Combine(browser, "Dropped"), Path.Combine(browser, "EBWebView", "Crashpad", "reports") }) Remove(folder);
        CleanExports(Path.GetTempPath());
    }
    /// <summary>How many days a copy stays that somebody has worked in.</summary>
    const int KeptCopies = 30;
    /// <summary>Throws away what was only looked at. Windows marks a file as soon as anybody writes to it, so one that was saved from Word is known by that and stays for a while: it may be the only place where the work is.</summary>
    internal static void CleanCopies(string folder, DateTime before)
    {
        try { if (Directory.Exists(folder)) foreach (var d in new DirectoryInfo(folder).GetDirectories()) if (!d.GetFiles().Any(f => Worked(f) && f.LastWriteTimeUtc > before)) Remove(d.FullName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.GetType()); }
        static bool Worked(FileInfo f) => f.Attributes.HasFlag(FileAttributes.Archive) && !f.Attributes.HasFlag(FileAttributes.ReadOnly) && !f.Name.StartsWith("~$", StringComparison.Ordinal) && !f.Extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase);
    }
    /// <summary>The Outlook reader names its folders "correspo-" and six characters. One older than an hour belongs to a run that ended.</summary>
    internal static void CleanExports(string temp)
    {
        try { foreach (var d in new DirectoryInfo(temp).GetDirectories("correspo-*").Where(d => d.Name.Length == 15 && d.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1))) Remove(d.FullName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.GetType()); }
    }
    static void Remove(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(folder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.GetType()); }
    }
    /// <summary>Writes a private copy marked as coming from the internet, so Office asks once before it can be edited. It can be edited and saved like any other file:
    /// up to 1.4.0 it was read-only, and so was whatever was dragged or copied out of an email.</summary>
    public async Task<string> TemporaryAsync(string name, byte[] bytes, string? code = null)
    {
        var folder = Path.Combine(Opened, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Files.SafeName(name));
        await File.WriteAllBytesAsync(path, bytes);
        await Files.MarkFromInternetAsync(path, code);
        File.SetAttributes(path, FileAttributes.Normal); // from here on Windows says whether anybody has written to it
        return path;
    }
    /// <summary>The message as an .eml file. The original MIME when the mailbox has it, otherwise rebuilt from the original parts.</summary>
    public async Task<byte[]> ExportAsync(MessageRow row, CancellationToken cancel, Workspace? from = null)
    {
        var work = from ?? Work;
        var raw = await work.Provider.ContentAsync(row.Key, cancel);
        if (raw.Mime != null) return raw.Mime;
        var content = await work.Mailbox.ContentAsync(row.Key, cancel); var h = row.Header;
        var files = new List<(DraftAttachment, byte[])>();
        foreach (var a in content.Attachments.Where(a => a.Kind != AttachmentKind.CloudLink))
        {
            var bytes = await work.Mailbox.AttachmentAsync(row.Key, a.Id, cancel);
            files.Add((new DraftAttachment(a.Id, a.Name, a.ContentType, bytes.Length, "", a.Inline, a.ContentId, null, a.Kind), bytes));
        }
        return await Task.Run(() => work.Formats.Encode(new OutgoingMessage
        {
            From = h.From, Sender = h.Sender, To = h.To, Cc = h.Cc, Subject = h.Subject, Html = content.Html, InternetMessageId = h.InternetMessageId,
            InReplyTo = h.InReplyTo, References = h.References, Date = h.Sent, Importance = h.Importance, Sensitivity = h.Sensitivity, Attachments = files, Format = content.Native == BodyFormat.PlainText ? BodyFormat.PlainText : BodyFormat.Html
        }), cancel);
    }

    public async Task CloseAsync()
    {
        closed = true; SavePreferences();
        if (Work != null) await Work.DisposeAsync();
        Surface.Dispose();
        CleanOpened();
    }
}

public static class Files
{
    /// <summary>A file named after a subject. The bars many subjects are divided with can't stand in a name, so a dash stands for each.</summary>
    public static string Titled(string subject, string extension) => SafeName((SubjectText.Display(subject) is { Length: > 0 } s ? s.Replace(" | ", " - ") : "Message") + extension);
    public static string SafeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        // Bidi overrides can disguise an extension, so they never reach the disk or the screen.
        var clean = Tidy(new string(FileNames.Readable(name).Where(c => !bad.Contains(c)).ToArray()));
        if (clean.Length == 0) clean = "attachment";
        string stem = Path.GetFileNameWithoutExtension(clean), extension = Path.GetExtension(clean);
        if (extension.Length > 20) { stem = clean; extension = ""; }
        if (System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(con|prn|aux|nul|com\d|lpt\d)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) stem = "_" + stem;
        return (stem.Length > 150 ? Tidy(FileNames.Head(stem, 150)) : stem) + extension;
    }
    /// <summary>Windows ignores dots and spaces at the end of a name, so what stands before them would be the real extension.</summary>
    static string Tidy(string name)
    {
        int end = name.Length;
        while (end > 0 && (name[end - 1] == '.' || char.IsWhiteSpace(name[end - 1]))) end--;
        return name[..end].TrimStart();
    }
    /// <summary>A name that doesn't exist yet: "Report (2).pdf". Never overwrites.</summary>
    public static string Free(string folder, string name)
    {
        name = SafeName(name);
        var path = Path.Combine(folder, name);
        for (int i = 2; File.Exists(path) || Directory.Exists(path); i++) path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        return path;
    }
    /// <param name="code">A line of its own in the same mark, by which Correspo knows the file again. Programs that read the mark pass over lines they don't know.</param>
    public static async Task MarkFromInternetAsync(string path, string? code = null)
    {
        try { await File.WriteAllTextAsync(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n" + (code == null ? "" : SavedFiles.Line + code + "\r\n")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { Debug.WriteLine(ex.GetType()); }
    }
    internal static readonly HashSet<string> blocked = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ade", ".adp", ".app", ".appcontent-ms", ".appinstaller", ".application", ".appref-ms", ".appx", ".appxbundle", ".asp", ".aspx", ".asx", ".bas", ".bat", ".bgi", ".cab", ".cer", ".chm", ".cmd", ".cnt", ".com", ".cpl", ".crt", ".csh",
        ".der", ".diagcab", ".exe", ".fxp", ".gadget", ".grp", ".hlp", ".hpj", ".hta", ".htc", ".img", ".inf", ".ins", ".iso", ".isp", ".its", ".jar", ".jnlp", ".js", ".jse", ".ksh", ".library-ms", ".lnk",
        ".mad", ".maf", ".mag", ".mam", ".maq", ".mar", ".mas", ".mat", ".mau", ".mav", ".maw", ".mcf", ".mda", ".mdb", ".mde", ".mdt", ".mdw", ".mdz", ".msc", ".msh", ".msh1", ".msh1xml", ".msh2", ".msh2xml",
        ".mshxml", ".msi", ".msix", ".msixbundle", ".msp", ".mst", ".msu", ".ops", ".osd", ".pcd", ".pif", ".pl", ".plg", ".prf", ".prg", ".printerexport", ".ps1", ".ps1xml", ".ps2", ".ps2xml", ".psc1", ".psc2", ".psd1", ".psdm1", ".pst",
        ".py", ".pyc", ".pyo", ".pyw", ".pyz", ".pyzw", ".reg", ".scf", ".scr", ".sct", ".search-ms", ".settingcontent-ms", ".shb", ".shs", ".theme", ".tmp", ".udl", ".url", ".vb", ".vbe", ".vbp", ".vbs", ".vhd", ".vhdx",
        ".vsmacros", ".vsw", ".webpnp", ".website", ".ws", ".wsc", ".wsf", ".wsh", ".xbap", ".xll", ".xnk"
    };
    /// <summary>Outlook's Level 1 list, Windows app packages and disk images. These can run code when opened, so Correspo never opens them. The name on disk decides, not the one in the message.</summary>
    public static bool Blocked(string name) => blocked.Contains(Path.GetExtension(SafeName(name)));
}
