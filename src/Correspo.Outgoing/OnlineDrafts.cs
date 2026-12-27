using System.Security.Cryptography;
using System.Text;

namespace Correspo.Outgoing;

/// <summary>Something about a draft that its writer should hear of.</summary>
/// <param name="Both">It was changed here and elsewhere, so there are two now. Otherwise it vanished from the mailbox, and here it lies in the bin.</param>
public sealed record DraftNews(Guid Draft, string Subject, bool Both);

/// <summary>
/// Keeps the drafts of this PC in the Drafts folder of their mailbox as well, so that one can be finished on a phone or in Outlook, and takes over what was changed there. The draft on this PC is saved first and
/// never waits for any of this. It looks at a draft when that has rested for a moment or when the mailbox says that its copy changed. Between those times it does nothing.
/// Words are never lost to it: a draft that was changed in both places becomes two, and one that vanished elsewhere goes to the bin.
/// </summary>
public sealed class OnlineDrafts : IAsyncDisposable
{
    /// <summary>How long a draft has to rest before it is put into the mailbox. Undoing a discard is possible for about as long.</summary>
    internal TimeSpan Quiet { get; set; } = TimeSpan.FromSeconds(10);
    internal TimeSpan Soon { get; set; } = TimeSpan.FromSeconds(1);
    /// <summary>After opening the mailbox, everything else goes first.</summary>
    static readonly TimeSpan Settling = TimeSpan.FromSeconds(20);
    static readonly TimeSpan[] Again = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(20), TimeSpan.FromHours(1)];

    readonly IMailbox mailbox;
    readonly DraftStore drafts;
    readonly ReplyPlanner planner;
    readonly IMessageFormats formats;
    readonly TimeProvider clock;
    readonly Lock gate = new();
    /// <summary>When each draft is to be looked at.</summary>
    readonly Dictionary<Guid, DateTimeOffset> due = [];
    readonly Dictionary<Guid, int> failed = [];
    /// <summary>Its copy may be gone or different, so the mailbox has to be asked.</summary>
    readonly HashSet<Guid> doubted = [];
    /// <summary>What the mailbox didn't take. The same draft isn't offered again until it changes.</summary>
    readonly Dictionary<Guid, (int Revision, string Why)> refused = [];
    volatile IReadOnlyDictionary<MessageKey, Guid> known = new Dictionary<MessageKey, Guid>();
    readonly SemaphoreSlim turn = new(1, 1), adopting = new(1, 1);
    readonly CancellationTokenSource closing = new();
    readonly ITimer timer;
    Task started = Task.CompletedTask;
    /// <summary>Until every draft has been looked at once since the mailbox was opened.</summary>
    bool fresh = true, all;

    public OnlineDrafts(IMailbox mailbox, DraftStore drafts, ReplyPlanner planner, IMessageFormats formats, TimeProvider clock)
    {
        (this.mailbox, this.drafts, this.planner, this.formats, this.clock) = (mailbox, drafts, planner, formats, clock);
        timer = clock.CreateTimer(_ => _ = RunAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Whether drafts that aren't in the mailbox yet are to go there. One that is already there stays the same in both places.</summary>
    public Func<bool>? Wanted { get; set; }
    /// <summary>Whether somebody has this draft open. Its words don't change under their hands.</summary>
    public Func<Guid, bool>? Open { get; set; }
    public event Action<DraftNews>? News;
    /// <summary>Whether drafts of this account can be in its mailbox at all.</summary>
    public bool Holds(string account) => mailbox.Provider.ServiceOf(account) is IDraftFolder;
    /// <summary>Whether this draft is in the mailbox too, or about to be.</summary>
    public async Task<bool> LinkedAsync(Guid draft) => await drafts.CopyAsync(draft, CancellationToken.None).ConfigureAwait(false) != null;
    /// <summary>Why the mailbox didn't take this draft as it is now. Null when nothing is wrong.</summary>
    public string? Refusal(Guid draft) { lock (gate) return refused.TryGetValue(draft, out var no) ? no.Why : null; }

    public void Start(TimeSpan? after = null)
    {
        drafts.Changed += OnDraft; mailbox.Changed += OnMailbox; mailbox.Provider.ConnectionChanged += OnConnection;
        started = Task.Run(async () =>
        {
            try
            {
                await LearnAsync().ConfigureAwait(false);
                await Task.Delay(after ?? Settling, clock, closing.Token).ConfigureAwait(false);
                foreach (var id in (await drafts.AllAsync(closing.Token).ConfigureAwait(false)).Select(d => d.Id).Concat((await drafts.CopiesAsync(closing.Token).ConfigureAwait(false)).Select(c => c.Draft)).Distinct().ToArray()) Plan(id, TimeSpan.Zero, false);
                all = true;
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or MailException) { }
        });
    }
    /// <summary>The switch was turned on, so the drafts that stayed on this PC go to the mailbox now.</summary>
    public async Task ReviewAsync() { foreach (var d in await drafts.AllAsync(closing.Token).ConfigureAwait(false)) Plan(d.Id, Soon, false); }
    async Task LearnAsync() => known = (await drafts.CopiesAsync(closing.Token).ConfigureAwait(false)).Where(c => c.Id != null).DistinctBy(c => (c.Account, c.Id)).ToDictionary(c => new MessageKey(c.Account, c.Id!), c => c.Draft);

    // ---- When ----

    void OnDraft(Guid id) => Plan(id, Quiet, true);
    /// <summary>The draft was closed. There is no reason to wait any longer.</summary>
    public void Closed(Guid id) => Plan(id, Soon, true);
    void OnMailbox(MailboxChange change)
    {
        var mine = known; if (mine.Count == 0) return;
        foreach (var key in change.Removed) if (mine.TryGetValue(key, out var id)) { lock (gate) doubted.Add(id); Plan(id, Soon, false); }
        foreach (var key in change.Added.Concat(change.Updated)) if (mine.TryGetValue(key, out var id)) Plan(id, Soon, false);
    }
    void OnConnection(Connection now)
    {
        if (now != Connection.Online) return;
        Guid[] waiting; lock (gate) waiting = [.. failed.Keys];
        foreach (var id in waiting) Plan(id, Soon, false);
    }
    /// <param name="later">A new change starts the wait again. Anything else only brings the look forward.</param>
    void Plan(Guid id, TimeSpan after, bool later)
    {
        lock (gate)
        {
            if (closing.IsCancellationRequested) return;
            var at = clock.GetUtcNow() + after;
            due[id] = later || !due.TryGetValue(id, out var before) || at < before ? at : before;
            Arm();
        }
    }
    void Arm()
    {
        if (closing.IsCancellationRequested) return;
        if (due.Count == 0) { timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); return; }
        var wait = due.Values.Min() - clock.GetUtcNow(); timer.Change(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    async Task RunAsync()
    {
        try
        {
            if (!await turn.WaitAsync(0).ConfigureAwait(false)) return; // Whoever is at it sets the clock again at the end.
            try
            {
                while (Next(clock.GetUtcNow()) is { } id)
                    try { await OneAsync(id, closing.Token).ConfigureAwait(false); lock (gate) failed.Remove(id); }
                    // The draft was saved in this very moment, so it is looked at once more.
                    catch (MailException ex) when (ex.Error == MailError.Conflict) { Plan(id, Quiet, true); }
                    catch (MailException ex) { int times; lock (gate) { Trouble = ex.Error + ": " + ex.Message; times = failed.GetValueOrDefault(id); failed[id] = times + 1; } Plan(id, Again[Math.Min(times, Again.Length - 1)], true); }
                if (all) fresh = false;
            }
            finally { turn.Release(); lock (gate) Arm(); }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }
    Guid? Next(DateTimeOffset now)
    {
        lock (gate)
        {
            if (closing.IsCancellationRequested) return null;
            foreach (var (id, at) in due.OrderBy(d => d.Value)) if (at <= now) { due.Remove(id); return id; }
            return null;
        }
    }

    // ---- One draft ----

    async Task OneAsync(Guid id, CancellationToken cancel)
    {
        var copy = await drafts.CopyAsync(id, cancel).ConfigureAwait(false); var draft = await drafts.GetAsync(id, cancel).ConfigureAwait(false);
        if (draft is null or { State: DraftState.Sent }) { lock (gate) refused.Remove(id); if (copy != null) await PartAsync(copy, draft != null, cancel).ConfigureAwait(false); return; }
        // On its way out. It is looked at again when that is settled.
        if (draft.State is not (DraftState.Editing or DraftState.Failed) || mailbox.Provider.ServiceOf(draft.Account) is not IDraftFolder folder || mailbox.Accounts.FirstOrDefault(a => a.Id == draft.Account) is not { } account) return;
        // Written from another account now. The copy in the first mailbox goes, as it does when a draft is sent.
        if (copy != null && copy.Account != draft.Account) { await PartAsync(copy, true, cancel).ConfigureAwait(false); copy = null; }
        bool open = Open?.Invoke(id) == true;
        if (copy == null && (Wanted?.Invoke() == false || !Worth(draft, open))) return;
        if (copy?.Old != null) copy = await TidyAsync(copy, folder, cancel).ConfigureAwait(false);

        string print = copy?.Revision == draft.Revision && copy.Print.Length > 0 ? copy.Print : Outbox.Fingerprint(draft); bool changed = copy?.Id == null || print != copy.Print;
        if (changed) { lock (gate) if (refused.TryGetValue(id, out var no) && no.Revision == draft.Revision) return; }
        else if (!await DoubtfulAsync(copy!, cancel).ConfigureAwait(false)) return;
        Reachable(draft.Account);

        // One that was on its way when Correspo stopped or the line broke. Arrived whole, it is the copy. Otherwise whatever arrived of it is taken away, and the draft goes there once more.
        if (copy?.Next is { } lost)
        {
            if ((await folder.DraftAsync(draft.Account, null, lost, cancel).ConfigureAwait(false)).Draft is { } stray)
            {
                if (copy.NextPrint == print && await SimilarAsync(stray, draft, cancel).ConfigureAwait(false)) { await ArriveAsync(copy, stray, draft, lost, print, cancel).ConfigureAwait(false); return; }
                await BinAsync(folder, stray.Header.Key, cancel).ConfigureAwait(false);
            }
            await drafts.NoteAsync(copy = copy with { Next = null, NextPrint = null }, cancel).ConfigureAwait(false);
        }
        var (there, kept) = copy?.Id == null ? default : await folder.DraftAsync(draft.Account, copy.Id, copy.Mark, cancel).ConfigureAwait(false);
        bool same = there != null && Same(copy!, there);
        if (!changed)
        {
            if (same) { Settle(id); if (there!.Header.Stamp != copy!.Stamp || there.Header.Key.Id != copy.Id) await NoteAsync(copy with { Id = there.Header.Key.Id, Stamp = there.Header.Stamp, Words = there.Words }, cancel).ConfigureAwait(false); return; }
            // It is looked at again as soon as it is closed.
            if (open) { lock (gate) doubted.Add(id); return; }
            if (there != null)
            {
                var next = await planner.ContinueAsync(there.Header, account, draft, cancel).ConfigureAwait(false);
                // Fetching it took a moment, and somebody may have opened the draft in the meantime.
                if (Open?.Invoke(id) == true) { lock (gate) doubted.Add(id); return; }
                await drafts.SaveAsync(next, saved => Linked(there, saved, copy!.Mark), cancel).ConfigureAwait(false);
                Settle(id); await LearnAsync().ConfigureAwait(false); return;
            }
            // Sent or thrown away elsewhere.
            await drafts.DiscardAsync(id, cancel).ConfigureAwait(false); await ForgetAsync(id, cancel).ConfigureAwait(false);
            // The mailbox still has it, and there it can be found. Otherwise the only copy left is the one in the bin here, and somebody has to be told.
            if (!kept) News?.Invoke(new(id, draft.Subject, false));
            return;
        }
        if (there != null && !same)
        {
            // The words that are there may be the ones from here, when only the note about them was lost.
            if (await SimilarAsync(there, draft, cancel).ConfigureAwait(false)) { await NoteAsync(Linked(there, draft, copy!.Mark), cancel).ConfigureAwait(false); Settle(id); return; }
            // Neither version may be lost. The other one stays in the mailbox as a draft of its own.
            await ForgetAsync(id, cancel).ConfigureAwait(false); (copy, there) = (null, null); News?.Invoke(new(id, draft.Subject, true));
        }
        await PutAsync(folder, draft, account, copy ?? new(id, draft.Account), there, print, cancel).ConfigureAwait(false);
    }

    async Task PutAsync(IDraftFolder folder, Draft draft, Account account, OnlineCopy copy, OnlineDraft? there, string print, CancellationToken cancel)
    {
        string domain = draft.From.Domain, mark = $"draft-{Guid.NewGuid():N}@{(domain.Length > 0 && domain.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') ? domain : "correspo.invalid")}", files = Files(draft);
        string? over = folder.Replaces && there != null && copy.Files == files ? there.Header.Key.Id : null; if (over != null) mark = copy.Mark;
        try
        {
            var parcel = await PackAsync(draft, account, mark, cancel).ConfigureAwait(false);
            if (over == null) await drafts.NoteAsync(copy = copy with { Next = mark, NextPrint = print }, cancel).ConfigureAwait(false);
            var made = await folder.PutDraftAsync(parcel, over, cancel).ConfigureAwait(false);
            await ArriveAsync(copy, made, draft, made.Header.Key.Id == over ? copy.Mark : mark, print, cancel).ConfigureAwait(false);
        }
        catch (MailException ex) when (ex.Error is MailError.Rejected or MailError.TooLarge or MailError.AccessDenied or MailError.NotSupported or MailError.Invalid or MailError.ReadOnly)
        {
            lock (gate) refused[draft.Id] = (draft.Revision, ex.Message);
            // Without a copy that can be kept the same, the two go separate ways, and both are seen.
            if (copy.Id == null || ex.Error == MailError.NotSupported) await ForgetAsync(draft.Id, cancel).ConfigureAwait(false);
            else if (copy.Next != null) await drafts.NoteAsync(copy with { Next = null, NextPrint = null }, cancel).ConfigureAwait(false);
        }
    }
    /// <summary>The mailbox has it. What was there before it goes.</summary>
    async Task ArriveAsync(OnlineCopy before, OnlineDraft made, Draft draft, string mark, string print, CancellationToken cancel)
    {
        var next = Linked(made, draft, mark) with { Print = print, Old = before.Id is { } was && was != made.Header.Key.Id ? was : null };
        await NoteAsync(next, CancellationToken.None).ConfigureAwait(false); Settle(draft.Id); lock (gate) refused.Remove(draft.Id);
        if (next.Old != null) await TidyAsync(next, null, cancel).ConfigureAwait(false);
    }

    /// <summary>The draft was sent or thrown away here, so its copy goes too. One that was changed elsewhere since stays, because its words exist nowhere else.</summary>
    async Task PartAsync(OnlineCopy copy, bool sent, CancellationToken cancel)
    {
        if (!sent && await drafts.GetAsync(copy.Draft, cancel).ConfigureAwait(false) == null)
        {
            var fate = await drafts.FateAsync(copy.Draft, cancel).ConfigureAwait(false);
            if (fate == null) { await ForgetAsync(copy.Draft, cancel).ConfigureAwait(false); return; }
            sent = fate == DraftState.Sent;
        }
        if (mailbox.Provider.ServiceOf(copy.Account) is not IDraftFolder folder || mailbox.Accounts.All(a => a.Id != copy.Account)) return;
        Reachable(copy.Account);
        if (copy.Next is { } lost && (await folder.DraftAsync(copy.Account, null, lost, cancel).ConfigureAwait(false)).Draft is { } stray) await BinAsync(folder, stray.Header.Key, cancel).ConfigureAwait(false);
        if (copy.Old is { } old) await BinAsync(folder, new(copy.Account, old), cancel).ConfigureAwait(false);
        if (copy.Id != null && (await folder.DraftAsync(copy.Account, copy.Id, copy.Mark, cancel).ConfigureAwait(false)).Draft is { } there && Same(copy, there))
            // Outlook, too, puts a discarded draft into Deleted Items.
            if (!sent && mailbox.Folders.FirstOrDefault(f => f.Account == copy.Account && f.Kind == FolderKind.Deleted) is { } bin) await ChangeAsync(new MailChange.Move([there.Header.Key], bin.Id), cancel).ConfigureAwait(false);
            else await EraseAsync(there.Header.Key, cancel).ConfigureAwait(false);
        await ForgetAsync(copy.Draft, cancel).ConfigureAwait(false);
    }

    /// <param name="late">Set when the line broke before the old one could go. Somebody may have written in it since.</param>
    async Task<OnlineCopy> TidyAsync(OnlineCopy copy, IDraftFolder? late, CancellationToken cancel)
    {
        MessageKey old = new(copy.Account, copy.Old!); await (late == null ? EraseAsync(old, cancel) : BinAsync(late, old, cancel)).ConfigureAwait(false); copy = copy with { Old = null };
        await drafts.NoteAsync(copy, cancel).ConfigureAwait(false); return copy;
    }
    /// <summary>An old version whose turn to go was missed. It goes where it can still be found, because it may hold words that are nowhere else.</summary>
    async Task BinAsync(IDraftFolder folder, MessageKey old, CancellationToken cancel)
    {
        if ((await folder.DraftAsync(old.Account, old.Id, "", cancel).ConfigureAwait(false)).Draft is not { } there) return;
        await (mailbox.Folders.FirstOrDefault(f => f.Account == old.Account && f.Kind == FolderKind.Deleted) is { } bin ? ChangeAsync(new MailChange.Move([there.Header.Key], bin.Id), cancel) : EraseAsync(there.Header.Key, cancel)).ConfigureAwait(false);
    }
    Task EraseAsync(MessageKey key, CancellationToken cancel) => ChangeAsync(new MailChange.Purge([key]), cancel);
    /// <summary>Through the index where it knows the message, so that it leaves the lists at once.</summary>
    async Task ChangeAsync(MailChange change, CancellationToken cancel)
    {
        bool listed = await mailbox.HeaderAsync(change.Items[0], cancel).ConfigureAwait(false) != null;
        var done = (listed ? await mailbox.ApplyAsync(change, cancel).ConfigureAwait(false) : await mailbox.Provider.ApplyAsync(change, cancel).ConfigureAwait(false))[0];
        if (!done.Ok && done.Error != MailError.NotFound) throw new MailException(done.Error is MailError.Conflict or null ? MailError.Timeout : done.Error.Value, done.Message ?? "The mailbox didn't take the change.");
    }

    async Task NoteAsync(OnlineCopy copy, CancellationToken cancel) { await drafts.NoteAsync(copy, cancel).ConfigureAwait(false); await LearnAsync().ConfigureAwait(false); }
    async Task ForgetAsync(Guid id, CancellationToken cancel) { await drafts.ForgetCopyAsync(id, cancel).ConfigureAwait(false); await LearnAsync().ConfigureAwait(false); Settle(id); }
    void Settle(Guid id) { lock (gate) doubted.Remove(id); }
    void Reachable(string account)
    {
        if (mailbox.Provider.ConnectionOf(account) is Connection.Offline or Connection.SignInRequired or Connection.Failed) throw new MailException(MailError.Offline, "The mailbox can't be reached at the moment.");
    }

    // ---- What is the same ----

    static bool Same(OnlineCopy copy, OnlineDraft there) => there.Header.Stamp == copy.Stamp && there.Header.Key.Id == copy.Id || there.Words.Length > 0 && there.Words == copy.Words;
    /// <summary>A draft from elsewhere is found again by its own message id, if that is one that can be asked for.</summary>
    static string MarkOf(MessageHeader h) => h.InternetMessageId.Trim(' ', '<', '>') is { Length: > 5 and < 200 } id && id.Contains('@') && id.All(c => char.IsAsciiLetterOrDigit(c) || "@.-_+=$%!#".Contains(c)) ? id : "";
    static OnlineCopy Linked(OnlineDraft there, Draft draft, string mark) => new(draft.Id, draft.Account, there.Header.Key.Id, mark, there.Header.Stamp, there.Words, draft.Revision, Outbox.Fingerprint(draft), Files(draft));
    /// <summary>Whether the index gives a reason to ask the mailbox. After a start, a copy it doesn't know may have gone in the meantime.</summary>
    async Task<bool> DoubtfulAsync(OnlineCopy copy, CancellationToken cancel)
    {
        lock (gate) if (doubted.Contains(copy.Draft)) return true;
        return await mailbox.HeaderAsync(new(copy.Account, copy.Id!), cancel).ConfigureAwait(false) is not { } header ? fresh
            : header.Stamp != copy.Stamp || mailbox.Folders.FirstOrDefault(f => f.Account == copy.Account && f.Id == header.FolderId)?.Kind is var kind && (kind is FolderKind.Deleted or FolderKind.Junk or FolderKind.Sent || !header.Draft && kind != FolderKind.Drafts);
    }
    /// <summary>The same people, subject, text and files. The text has to be fetched for it, so this is only asked before one draft is made into two.</summary>
    async Task<bool> SimilarAsync(OnlineDraft there, Draft draft, CancellationToken cancel)
    {
        static string People(IEnumerable<MailAddress> list) => string.Join(",", list.Select(p => p.Address.Trim().ToLowerInvariant()).Order());
        static string Text(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format));
        static string Names(IEnumerable<string> names) => string.Join("|", names.Order(StringComparer.Ordinal));
        var h = there.Header; if (People(h.To) != People(draft.To) || People(h.Cc) != People(draft.Cc) || People(h.Bcc) != People(draft.Bcc) || h.Subject.Trim() != draft.Subject.Trim()) return false;
        var content = formats.Read(h.Key, await mailbox.Provider.ContentAsync(h.Key, cancel).ConfigureAwait(false));
        return Text(content.Html is { Length: > 0 } html ? formats.PlainText(html) : content.Text) == Text(formats.PlainText(draft.Html)) && Names(content.Attachments.Where(a => a.Listed).Select(a => a.Name)) == Names(draft.Attachments.Where(a => !a.Inline && a.Kind != AttachmentKind.CloudLink).Select(a => a.Name));
    }
    static string Files(Draft draft) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{draft.Format}|{draft.Sensitivity}|" + string.Join('|', SendRules.Travelling(draft).Where(a => a.Kind != AttachmentKind.CloudLink).Select(a => $"{a.Sha256}/{a.Name}/{a.Inline}/{a.ContentId}").Order(StringComparer.Ordinal)))))[..16];
    /// <summary>An answer that was only opened has a subject and people already, and nobody has written it.</summary>
    bool Worth(Draft d, bool open) => !(open && d.Revision <= 1) && (d.To.Count + d.Cc.Count + d.Bcc.Count > 0 || d.Subject.Trim().Length > 0 || d.Attachments.Any(a => !a.Inline) || formats.PlainText(d.Html).Trim().Length > 0);

    async Task<Submission> PackAsync(Draft draft, Account account, string mark, CancellationToken cancel)
    {
        static MailAddress[] Whole(IEnumerable<MailAddress> list) => [.. list.Where(p => p.Address.Contains('@'))];
        var files = new List<(DraftAttachment, byte[])>();
        foreach (var a in SendRules.Travelling(draft)) files.Add((a with { SourcePath = null }, a.Kind == AttachmentKind.CloudLink ? [] : await drafts.ReadAsync(a, cancel).ConfigureAwait(false)));
        MailAddress[] to = Whole(draft.To), cc = Whole(draft.Cc), bcc = Whole(draft.Bcc);
        var mime = await Task.Run(() => formats.Encode(new OutgoingMessage
        {
            From = draft.From, To = to, Cc = cc, Subject = draft.Subject, Html = draft.Html, Format = draft.Format, InternetMessageId = $"<{mark}>", InReplyTo = draft.InReplyTo, References = draft.References,
            Date = TimeZoneInfo.ConvertTime(draft.Updated, clock.LocalTimeZone), Importance = draft.Importance, Sensitivity = draft.Sensitivity, ReadReceipt = draft.ReadReceipt, DeliveryReceipt = draft.DeliveryReceipt,
            Attachments = files, Signature = draft.Sealed, Unsent = true
        }), cancel).ConfigureAwait(false);
        return mime.Length > SendRules.MessageLimit ? throw new MailException(MailError.TooLarge, "It is too large for the mailbox. Remove an attachment or share a link instead.")
            : new(draft.Account, mark, draft.From, to, cc, bcc, mime, $"<{mark}>", SharedMailbox: draft.SharedMailbox);
    }

    // ---- Going on with a draft from elsewhere ----

    /// <summary>The draft on this PC that belongs to one in the mailbox. The first time it is brought here, and from then on both are kept the same.</summary>
    /// <returns>Null when this mailbox keeps no drafts for Correspo, so that it can only be read.</returns>
    public async Task<Draft?> ContinueAsync(MessageHeader online, CancellationToken cancel)
    {
        if (online.Kind != ItemKind.Mail || mailbox.Provider.ServiceOf(online.Key.Account) is not IDraftFolder folder || !mailbox.Provider.InfoOf(online.Key.Account).Can(Capability.Send) || mailbox.Accounts.FirstOrDefault(a => a.Id == online.Key.Account) is not { } account) return null;
        await adopting.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            await LearnAsync().ConfigureAwait(false);
            if (known.TryGetValue(online.Key, out var here) && await drafts.GetAsync(here, cancel).ConfigureAwait(false) is { } mine) return mine;
            var (there, _) = await folder.DraftAsync(online.Key.Account, online.Key.Id, "", cancel).ConfigureAwait(false);
            if (there == null) throw new MailException(MailError.NotFound, "This draft isn't in the mailbox any more. It may have been sent or deleted somewhere else.");
            var draft = await drafts.SaveAsync(await planner.ContinueAsync(there.Header, account, null, cancel).ConfigureAwait(false), saved => Linked(there, saved, MarkOf(there.Header)), cancel).ConfigureAwait(false);
            await LearnAsync().ConfigureAwait(false); return draft;
        }
        finally { adopting.Release(); }
    }

    // ---- The end ----

    /// <summary>Whether something was written that isn't in the mailbox yet.</summary>
    public bool Waiting { get { lock (gate) return due.Keys.Any(id => !failed.ContainsKey(id)); } }
    /// <summary>What went wrong last. For the checks.</summary>
    internal string? Trouble { get; private set; }
    /// <summary>Something is being looked at, or its time has come. For the checks.</summary>
    internal bool Busy { get { lock (gate) return turn.CurrentCount == 0 || due.Values.Any(at => at <= clock.GetUtcNow()); } }
    /// <summary>Takes to the mailbox what still waits for its moment of rest, so that a draft can be finished on the phone right after Correspo was closed.</summary>
    public async Task FlushAsync(TimeSpan most)
    {
        lock (gate) { foreach (var id in due.Keys.Where(id => !failed.ContainsKey(id)).ToArray()) due[id] = clock.GetUtcNow(); if (due.Count == 0 && turn.CurrentCount == 1) return; }
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(closing.Token); hurry = enough;
        async Task AllAsync() { await RunAsync().ConfigureAwait(false); await turn.WaitAsync(closing.Token).ConfigureAwait(false); turn.Release(); }
        try { await AllAsync().WaitAsync(most, enough.Token).ConfigureAwait(false); } catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or ObjectDisposedException) { } finally { hurry = null; }
    }

    volatile CancellationTokenSource? hurry;
    /// <summary>Somebody waits for the end after all. What isn't in the mailbox yet goes there the next time.</summary>
    public void Hurry() { try { hurry?.Cancel(); } catch (ObjectDisposedException) { } }

    public async ValueTask DisposeAsync()
    {
        if (closing.IsCancellationRequested) return;
        drafts.Changed -= OnDraft; mailbox.Changed -= OnMailbox; mailbox.Provider.ConnectionChanged -= OnConnection;
        await closing.CancelAsync().ConfigureAwait(false); await timer.DisposeAsync().ConfigureAwait(false);
        await turn.WaitAsync().ConfigureAwait(false); await started.ConfigureAwait(false);
    }
}
