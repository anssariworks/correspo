using System.Diagnostics;
using Correspo.Outgoing;
using Correspo.SignIn;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>A line in the status bar. The optional action is its Undo or follow-up.</summary>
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
        Palette.Apply(Pref);
        Surface = new SurfaceHost(Path.Combine(profile, "browser"));
        Company = new(profile, clock); Accounts = new(profile); Registrations = new(profile); Updates = new(clock, () => Pref.AutoUpdates, Record); Saved = new(profile, clock, () => Pref.FindEmails && FileMenu.Possible, Record);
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
        bool words = next.SuggestWords != Pref.SuggestWords, online = next.DraftsOnline && !Pref.DraftsOnline, find = next.FindEmails != Pref.FindEmails;
        Pref = next; SavePreferences(); Restyle(); Work.Copies.Limit(Pref.CopiesRoom, Pref.CopiesDays); if (find) { if (Pref.FindEmails) FileMenu.Put(Record); else { FileMenu.Remove(Record); Saved.Clear(); } } if (words) _ = SuggestedWords.ChangedAsync(this); if (online) _ = Guard(Work.Online.ReviewAsync, "Not every draft could be put into the mailbox.");
    }
    public void Restyle() { Palette.Apply(Pref); Restyled?.Invoke(); }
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
        kind = Meant(kind); var next = await Task.Run(() => Workspace.OpenAsync(Profile, kind, Clock));
        await Kept.TakeInAsync(next); await SettleSignaturesAsync(next); Attach(next); Kept.Soon();
    }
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
        if (Work != null) { Work.Outbox.Progress -= OnProgress; Work.Online.News -= OnDraftNews; }
        if (next.Kind == Workspace.Together) Pref.Join(next.Owners.Select(o => o.Id));
        Work = next; next.Provider.Timed += Timings.Note; Pref.Mailbox = next.Kind; next.Company = Company; next.KeepsScheduled = () => Pref.ScheduleHere; next.Online.Wanted = () => Pref.DraftsOnline; next.Online.Open = Writing; next.Online.News += OnDraftNews; next.SpacesParagraphs = () => Pref.ParagraphGap; next.Copies.Limit(Pref.CopiesRoom, Pref.CopiesDays); _ = SuggestedWords.OpenedAsync(this);
        undo.Clear();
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
        kind = Meant(kind); if (switching || between == null && Holds(kind)) return;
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
        await Kept.TakeInAsync(next); await SettleSignaturesAsync(next); Attach(next); SavePreferences();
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

    readonly Stack<(string Title, Func<Task> Revert)> undo = new();
    public string? UndoTitle => undo.Count > 0 ? undo.Peek().Title : null;
    void Offer(string text, string title, Func<Task> revert)
    {
        undo.Push((title, revert)); UndoChanged?.Invoke();
        Say(text, "Undo", () => _ = UndoAsync());
    }
    public async Task UndoAsync()
    {
        if (undo.Count == 0) { Say("There is nothing to undo."); return; }
        var step = undo.Pop(); UndoChanged?.Invoke(); var work = Work; int before = refused;
        if (await Guard(step.Revert, "Undo did not finish.") && refused == before) { Say("Undone: " + step.Title.ToLowerInvariant()); return; }
        // Without a connection it can be tried again later.
        if (work == Work && work.Provider.Connection != Connection.Online) { undo.Push(step); UndoChanged?.Invoke(); }
    }
    /// <summary>Changes the mailbox didn't make. Undo reads it, so it never claims what didn't happen.</summary>
    int refused;

    // ---- Mail actions ------------------------------------------------------------------------------------------------

    /// <summary>A row and its copies in the same account. A copy in another mailbox stays as it is, because colleagues may be using it.</summary>
    static List<MessageKey> Keys(IEnumerable<MessageRow> rows) => rows.SelectMany(r => (r.Copies ?? []).Where(k => k.Account == r.Key.Account).Prepend(r.Key)).Where(k => !k.IsLocalDraft).Distinct().ToList();
    async Task<List<ItemResult>> ApplyAsync(IEnumerable<MailChange> changes, string failed)
    {
        var done = new List<ItemResult>(); var bad = new List<ItemResult>();
        foreach (var change in changes.Where(c => c.Items.Count > 0))
            foreach (var r in await Work.Mailbox.ApplyAsync(change, Work.Life)) (r.Ok ? done : bad).Add(r);
        refused += bad.Count;
        if (bad.Count > 0)
            Say($"{failed} {bad.Count} of {Plural(done.Count + bad.Count, "message")} did not change. {bad[0].Message}", problem: true);
        return done;
    }
    bool Allowed(Capability need) { if (Obstacle(need) is not { } why) return true; Say(why); return false; }

    public async Task SetUnreadAsync(IReadOnlyList<MessageRow> rows, bool unread, bool quiet = false)
    {
        if (quiet ? !Work.Can(Capability.ChangeState) : !Allowed(Capability.ChangeState)) return;
        if (unread && !quiet) KeptUnread?.Invoke(Keys(rows));
        var keys = Keys(rows.Where(r => r.Header.Unread != unread));
        if (keys.Count == 0) return;
        await Guard(async () =>
        {
            var done = (await ApplyAsync([new MailChange.SetUnread(keys, unread)], "Read state.")).Select(r => r.NewKey ?? r.Key).ToList();
            if (!unread && Pref.ReadReceipts == ReadReceipts.Always)
                foreach (var row in rows.Where(r => r.Header.ReadReceiptRequested && done.Contains(r.Key))) await AnswerReceiptAsync(row, true, true);
            if (!quiet && done.Count > 0)
                Offer($"Marked {(unread ? "unread" : "read")}", unread ? "Mark unread" : "Mark read", () => { if (!unread) KeptUnread?.Invoke(done); return ApplyAsync([new MailChange.SetUnread(done, !unread)], "Undo."); });
        }, "Could not change the read state.");
    }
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
        await Guard(async () =>
        {
            var done = await ApplyAsync([new MailChange.SetFlag(before.Keys.ToList(), flag)], "Flag.");
            if (done.Count == 0) return;
            string what = flag.State switch { FlagState.None => "Flag cleared", FlagState.Complete => "Marked complete", _ => flag.Due is { } due ? "Flagged for " + due.ToLocalTime().ToString("ddd d MMM") : "Flagged" };
            Offer(what, what, () => ApplyAsync(done.GroupBy(r => before[r.Key]).Select(g => new MailChange.SetFlag(g.Select(r => r.NewKey ?? r.Key).ToList(), g.Key)), "Undo."));
        }, "Could not change the flag.");
    }
    public async Task SetCategoriesAsync(IReadOnlyList<MessageRow> rows, string category, bool on)
    {
        if (!Allowed(Capability.ChangeState)) return;
        var before = rows.Where(r => !r.Key.IsLocalDraft).ToDictionary(r => r.Key, r => r.Header.Categories);
        MailChange Change(MessageKey key, IReadOnlyList<string> value) => new MailChange.SetCategories([key], value);
        IReadOnlyList<string> Next(IReadOnlyList<string> now) => on ? now.Append(category).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : now.Where(c => !c.Equals(category, StringComparison.OrdinalIgnoreCase)).ToList();
        await Guard(async () =>
        {
            var done = await ApplyAsync(before.Where(b => !Next(b.Value).SequenceEqual(b.Value)).Select(b => Change(b.Key, Next(b.Value))).ToList(), "Categories.");
            if (done.Count > 0) Offer(on ? $"Categorised as {category}" : $"Removed {category}", "Categorise", () => ApplyAsync(done.Select(r => Change(r.NewKey ?? r.Key, before[r.Key])), "Undo."));
        }, "Could not change categories.");
    }

    public Task MoveAsync(IReadOnlyList<MessageRow> rows, FolderKind kind, string verb) => MoveAsync(rows, account => Work.Folder(account, kind), verb);
    public Task MoveAsync(IReadOnlyList<MessageRow> rows, MailFolder folder) => MoveAsync(rows, account => account == folder.Account ? folder : null, "Moved to " + folder.Name);
    async Task MoveAsync(IReadOnlyList<MessageRow> rows, Func<string, MailFolder?> target, string verb)
    {
        if (!Allowed(Capability.Move)) return;
        await Guard(async () =>
        {
            var origin = new Dictionary<MessageKey, string>(); int skipped = 0;
            foreach (var key in Keys(rows))
            {
                if (target(key.Account) == null) { skipped++; continue; }
                if (await Work.Mailbox.HeaderAsync(key, Work.Life) is { } h && h.FolderId != target(key.Account)!.Id) origin[key] = h.FolderId;
            }
            string note = skipped > 0 ? $"{Plural(skipped, "message")} stayed in place, because the folder belongs to another account" : "";
            if (skipped > 0) Say(note, problem: true);
            else if (origin.Count == 0) { Say($"{(rows.Count == 1 ? "This message is" : "These messages are")} already there, or no longer in the mailbox."); return; }
            Removing?.Invoke(origin.Keys.ToList());
            var done = await ApplyAsync(origin.Keys.GroupBy(k => k.Account).Select(g => new MailChange.Move(g.ToList(), target(g.Key)!.Id)), "Move.");
            if (done.Count == 0) return;
            var back = done.GroupBy(r => (r.Key.Account, Folder: origin[r.Key])).Select(g => new MailChange.Move(g.Select(r => r.NewKey ?? r.Key).ToList(), g.Key.Folder)).ToList();
            var moved = done.Select(r => r.Key).ToHashSet(); var shown = rows.Where(r => moved.Contains(r.Key)).ToList(); int extra = done.Count - shown.Count;
            var elsewhere = shown.SelectMany(r => (r.Copies ?? []).Where(k => k.Account != r.Key.Account)).ToList();
            if (note.Length > 0) note = ". " + note;
            if (origin.Count > done.Count) note += $". {Plural(origin.Count - done.Count, "message")} did not move";
            if (elsewhere.Count > 0) note += $". {(elsewhere.Count == 1 ? "A copy stays" : "Copies stay")} in {string.Join(" and ", elsewhere.Select(k => Work.AccountOf(k.Account)?.Name ?? k.Account).Distinct())}";
            Offer((shown.Count > 1 ? $"{verb} ({shown.Count} messages)" : verb) + (extra > 0 ? ", including the matching copy" : "") + note, verb, () => ApplyAsync(back, "Undo."));
        }, "Could not move the message.");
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
                await Guard(async () => { Removing?.Invoke(gone.Select(r => r.Key).ToList()); var done = await ApplyAsync([new MailChange.Purge(gone.Select(r => r.Key).ToList())], "Delete."); if (done.Count > 0) Say($"{Plural(done.Count, "message")} deleted permanently"); }, "Could not delete the message.");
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
            if ((await ApplyAsync([new MailChange.Purge(keys)], "Empty folder.")).Count == keys.Count) Say($"{Plural(keys.Count, "message")} deleted permanently");
        }, "Could not empty the folder.");
    }
    async Task<List<MessageKey>> KeysInAsync(MailFolder folder) => (await Work.Mailbox.ListAsync(ListScope.Folder(folder.Account, folder.Id), BoxFilter.All, Work.Life)).Rows.Select(r => r.Key).Where(k => !k.IsLocalDraft).ToList();
    /// <summary>Deletes a folder the user made. Its messages go to Deleted Items, and Undo rebuilds the folder with everything in its place.</summary>
    public async Task DeleteFolderAsync(FrameWindow owner, MailFolder folder)
    {
        if (!Allowed(Capability.ManageFolders)) return;
        await Guard(async () =>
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
            Offer($"Folder {folder.Name} deleted", "Delete folder", async () =>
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
    void OnDraftNews(DraftNews news) => ui.InvokeAsync(() =>
    {
        string what = news.Subject.Trim().Length > 0 ? $"“{(news.Subject.Trim().Length > 60 ? news.Subject.Trim()[..59] + "…" : news.Subject.Trim())}”" : "A draft without a subject";
        if (news.Both) Say(what + " was also changed on another device. Both versions are in Drafts.");
        else Say(what + " is no longer in your mailbox. It was changed, sent or deleted on another device.", "Keep it here", () => _ = Guard(async () => { if (await Work.Drafts.RestoreAsync(news.Draft, Work.Life) is { } d) await OpenDraftAsync(d.Id); }, "Could not bring the draft back."));
    });
    /// <summary>Plans a message from the exact row given and opens it in the window that asked.</summary>
    public async Task<Draft?> ComposeAsync(FrameWindow window, ComposeMode mode, MessageRow? source, string? account = null, Identity? from = null, Func<Draft, Task<Draft>>? adjust = null)
    {
        Draft? draft = null; var work = Work;
        await Guard(async () =>
        {
            var owner = (source != null ? work.AccountOf(source.Key.Account) : account != null ? work.AccountOf(account) : null) ?? work.Primary ?? throw new MailException(MailError.Offline, "No account is available yet.");
            // Written for a shared mailbox, a message signs the way that mailbox does.
            from ??= Correspo.Outgoing.ReplyPlanner.Sender(mode, source?.Header, owner);
            draft = await work.Planner.PlanAsync(mode, source?.Header, owner, from, Signed(work, from.SharedMailbox ?? owner.Id).For(mode), work.Life);
            if (adjust != null) draft = await adjust(draft);
            draft = await work.Drafts.SaveAsync(draft, work.Life);
            // Another mailbox was opened in the meantime. The draft stays with the one it was asked for in.
            if (work == Work) window.OpenDraft(draft); else draft = null;
        }, mode == ComposeMode.New ? "Could not start a new message." : mode == ComposeMode.Resend ? "Could not prepare the message, so nothing was opened." : "Could not prepare the reply, so nothing was opened.");
        return draft;
    }
    /// <summary>The signatures messages from this account start with.</summary>
    public SignatureDefaults Signed(Workspace work, string account) => Company.Defaults(Pref, work.Kind, work.AccountOf(account));
    /// <summary>Throws a draft away wherever it is open. Its last words are saved first, so Undo brings all of it back.</summary>
    /// <param name="from">The mailbox the draft belongs to, when the question may be older than the present one.</param>
    public async Task DiscardAsync(Guid id, Workspace? from = null)
    {
        if (from != null && from != Work) { Say("This draft belongs to the other mailbox. Open that one to discard it."); return; }
        await Guard(async () =>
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
            Offer("Draft discarded", "Discard draft", async () => { if (await Work.Drafts.RestoreAsync(id, Work.Life) is { } d) await OpenDraftAsync(d.Id); });
        }, "Could not discard the draft.");
    }

    // ---- Files opened from messages ----------------------------------------------------------------------------------

    string Opened => Path.Combine(Profile, "opened");
    /// <summary>Private copies that a crash can leave behind: opened and dropped files, browser crash reports and unfinished Outlook exports.</summary>
    void CleanOpened()
    {
        string browser = Path.Combine(Profile, "browser");
        foreach (var folder in new[] { Opened, Path.Combine(browser, "Dropped"), Path.Combine(browser, "EBWebView", "Crashpad", "reports") }) Remove(folder);
        CleanExports(Path.GetTempPath());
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
    /// <summary>Writes a private read-only copy marked as coming from the internet, so Office opens it in Protected View.</summary>
    public async Task<string> TemporaryAsync(string name, byte[] bytes, string? code = null)
    {
        var folder = Path.Combine(Opened, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Files.SafeName(name));
        await File.WriteAllBytesAsync(path, bytes);
        await Files.MarkFromInternetAsync(path, code);
        File.SetAttributes(path, FileAttributes.ReadOnly);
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
        var clean = Tidy(new string(name.Where(c => !bad.Contains(c) && !PlainMarks.Steers(c)).ToArray()));
        if (clean.Length == 0) clean = "attachment";
        string stem = Path.GetFileNameWithoutExtension(clean), extension = Path.GetExtension(clean);
        if (extension.Length > 20) { stem = clean; extension = ""; }
        if (System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(con|prn|aux|nul|com\d|lpt\d)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) stem = "_" + stem;
        return (stem.Length > 150 ? Tidy(stem[..150]) : stem) + extension;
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
