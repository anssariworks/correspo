using System.Security.Cryptography;
using System.Text.Json;

namespace Correspo.Outgoing;

/// <summary>
/// Sends queued drafts exactly once. Every step is written to the journal before it is taken, so a crash at any point leaves one of two situations:
/// the token was never handed over, or it may have been and the mail service is asked about it before anything is repeated.
/// </summary>
public sealed class Outbox : IOutbox
{
    internal static readonly TimeSpan LongestHold = TimeSpan.FromDays(1), SubmitLimit = TimeSpan.FromMinutes(3), AskLimit = TimeSpan.FromSeconds(30);
    /// <summary>After this long nothing more is to be expected from asking.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);
    /// <summary>The slowest line that still gets a message through, in bytes a second. A line that stands still is noticed by the provider itself.</summary>
    const int Slowest = 20_000;
    const int AtOnce = 3;

    readonly IMailProvider provider;
    readonly IDraftStore drafts;
    readonly IMessageFormats formats;
    readonly TimeProvider clock;
    readonly SendRules rules;
    readonly Journal journal;
    readonly CancellationTokenSource closing = new();
    readonly SemaphoreSlim slots = new(AtOnce);
    /// <summary>Keeps the journal, the draft and the list of items in step while one of them enters or leaves the queue. Never held during a call to the service.</summary>
    readonly SemaphoreSlim commands = new(1, 1);
    readonly Dictionary<Guid, Item> items = [];
    readonly Queue<SendProgress> events = [];
    bool telling, disposed;

    public Outbox(IMailProvider provider, IDraftStore drafts, IMessageFormats formats, string directory, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        (this.provider, this.drafts, this.formats, this.clock) = (provider, drafts, formats, clock);
        rules = new SendRules(() => provider.Info, drafts as IStoredFiles, formats);
        journal = new Journal(directory);
        provider.ConnectionChanged += OnConnection;
        drafts.Changed += OnDraftChanged;
    }

    /// <summary>One queued message while the application runs.</summary>
    sealed class Item(Entry entry)
    {
        TaskCompletionSource signal = New();
        DateTimeOffset notBefore = DateTimeOffset.MinValue;
        int failures, wakes;
        static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Changed only by the item's own pump.</summary>
        public Entry Entry { get; set; } = entry;
        public SendProgress? Last { get; set; }
        public Task Pump { get; set; } = Task.CompletedTask;
        /// <summary>The latest hand-over, which may still be running after its time limit.</summary>
        public Task<SubmitResult>? Handover { get; set; }
        /// <summary>Stops a withdrawal and the scheduled moment itself from both deciding what became of a message.</summary>
        public SemaphoreSlim Turn { get; } = new(1, 1);
        /// <summary>How many hand-overs ended without an answer.</summary>
        public int Doubts { get; set; }
        public volatile bool Stopped;
        /// <summary>The writer says that it arrived.</summary>
        public volatile bool Went;

        public int Wakes { get { lock (this) return wakes; } }
        public (Task Signal, DateTimeOffset NotBefore) Watch() { lock (this) return (signal.Task, notBefore); }
        /// <summary>Tries again now, for example because the connection is back.</summary>
        public void Wake()
        {
            TaskCompletionSource done;
            lock (this) { notBefore = DateTimeOffset.MinValue; wakes++; (done, signal) = (signal, New()); }
            done.TrySetResult();
        }
        /// <summary>Waits longer after each failure. A wake-up that arrived since <paramref name="seen"/> was read cancels the wait.</summary>
        public void BackOff(DateTimeOffset now, int seen)
        {
            lock (this) if (wakes == seen) notBefore = now + Delay(++failures);
        }
        public void Recovered() { lock (this) failures = 0; }
    }

    internal static TimeSpan Delay(int failures) => TimeSpan.FromSeconds(Math.Min(5 * Math.Pow(2, Math.Clamp(failures, 1, 10) - 1), 300));

    public event Action<SendProgress>? Progress;

    /// <summary>The accounts whose scheduled messages stay here although their service could hold them.</summary>
    public Func<string, bool>? KeepHere { get; set; }
    public bool HoldsHere(string account) => !provider.InfoOf(account).Can(Capability.SendLater) || KeepHere?.Invoke(account) == true;
    /// <summary>Asked right before an email leaves for the first time: what speaks against it now, such as that another device has sent it meanwhile.</summary>
    public Func<Guid, Task<string?>>? Objection { get; set; }
    /// <summary>How late a message held here may still leave by itself. After that its writer is asked, because "good morning" two days later may do more harm than good.</summary>
    internal static readonly TimeSpan Late = TimeSpan.FromHours(12);
    static bool Held(Entry entry) => entry.Defer is { } due && due == entry.Release && due > entry.Queued;

    public IReadOnlyList<SendProgress> Pending
    {
        get { lock (items) return items.Values.Where(i => i.Last != null).OrderBy(i => i.Entry.Queued).Select(i => i.Last!).ToArray(); }
    }

    public SendCheck Check(Draft draft, Account account)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(account);
        return rules.Check(draft, account);
    }

    public async Task QueueAsync(Guid draft, TimeSpan hold, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(closing.IsCancellationRequested, this);
        if (hold < TimeSpan.Zero || hold > LongestHold) throw new ArgumentOutOfRangeException(nameof(hold));
        if (rules.CannotSend is { } reason) throw new MailException(provider.Info.Live ? MailError.ReadOnly : MailError.NotSupported, reason);
        var saved = await drafts.GetAsync(draft, cancel).ConfigureAwait(false) ?? throw new MailException(MailError.NotFound, "This draft no longer exists.");
        if (rules.Blockers(saved).FirstOrDefault() is { } blocker) throw new MailException(MailError.Invalid, blocker);

        await commands.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var now = clock.GetUtcNow();
            var (to, cc, bcc) = Envelope(saved);
            var (entry, added) = await journal.AddAsync(new Entry(draft, saved.Account, Guid.NewGuid().ToString("N"), Fingerprint(saved), Stage.Queued, now, saved.DeferUntil is { } due && due > now && HoldsHere(saved.Account) ? due.ToUniversalTime() : now + hold,
                saved.DeferUntil, to.Length + cc.Length + bcc.Length, null, 0), cancel).ConfigureAwait(false);
            if (!added)
            {
                if (entry.Stage == Stage.Sent) throw new MailException(MailError.Conflict, "This message was already sent.");
                return;
            }
            try
            {
                if (await MarkAsync(draft, DraftState.Queued, entry.Token).ConfigureAwait(false) == null) throw new MailException(MailError.NotFound, "This draft no longer exists.");
            }
            catch
            {
                // The caller is told that nothing was queued, so nothing may stay queued.
                await journal.RemoveAsync(entry).ConfigureAwait(false);
                if (Current(draft) is { } earlier) Drop(earlier.Entry);
                throw;
            }
            Launch(entry);
        }
        finally { commands.Release(); }
    }

    public async Task RetryAsync(Guid draft, CancellationToken cancel)
    {
        var entry = await journal.FindAsync(draft, cancel).ConfigureAwait(false);
        if (entry is null or { Stage: Stage.Failed }) await QueueAsync(draft, TimeSpan.Zero, cancel).ConfigureAwait(false);
        else Current(draft)?.Wake();
    }

    public async Task<bool> CancelAsync(Guid draft, CancellationToken cancel)
    {
        while (true)
        {
            var entry = await journal.FindAsync(draft, cancel).ConfigureAwait(false);
            if (entry == null)
                return await drafts.GetAsync(draft, cancel).ConfigureAwait(false) is { State: DraftState.Editing or DraftState.Failed };
            switch (entry.Stage)
            {
                case Stage.Queued or Stage.Failed: break;
                case Stage.Scheduled: return await WithdrawAsync(entry, cancel).ConfigureAwait(false);
                case Stage.Checking:
                    if (Current(draft)?.Handover is { IsCompleted: false }) return false;
                    if (await provider.SubmissionAsync(entry.Account, entry.Token, cancel).ConfigureAwait(false) == SubmissionState.NotFound) break;
                    Current(draft)?.Wake();
                    return false;
                default: return false;
            }
            // Fails when the message moved on since it was read above. Then the question is asked again from its new position.
            if (await ReturnAsync(entry).ConfigureAwait(false)) return true;
        }
    }

    public async Task<bool> DecideAsync(Guid draft, bool went, CancellationToken cancel)
    {
        if (Current(draft) is not { Last.Open: true } item || await journal.FindAsync(draft, cancel).ConfigureAwait(false) is not { Stage: Stage.Checking } entry) return false;
        await provider.DecideAsync(entry.Account, entry.Token, went, cancel).ConfigureAwait(false);
        if (!went) return await ReturnAsync(entry).ConfigureAwait(false);
        item.Went = true; item.Wake(); return true;
    }

    async Task<bool> ReturnAsync(Entry entry)
    {
        await commands.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await journal.RemoveAsync(entry).ConfigureAwait(false)) return false;
            Drop(entry);
            await MarkAsync(entry.Draft, DraftState.Editing).ConfigureAwait(false);
        }
        finally { commands.Release(); }
        Raise(new SendProgress(entry.Draft, DraftState.Editing, "Returned to Drafts", false));
        return true;
    }

    /// <summary>Takes a scheduled message back from the service. Its draft stays until the service has confirmed that.</summary>
    async Task<bool> WithdrawAsync(Entry entry, CancellationToken cancel)
    {
        var item = Current(entry.Draft);
        if (item != null) await item.Turn.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (await journal.FindAsync(entry.Draft, cancel).ConfigureAwait(false) != entry) return false;
            if (await provider.CancelDeferredAsync(entry.Account, entry.Token, cancel).ConfigureAwait(false)) return await ReturnAsync(entry).ConfigureAwait(false);
            item?.Wake();
            return false;
        }
        finally { item?.Turn.Release(); }
    }

    public async Task StartAsync(CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(closing.IsCancellationRequested, this);
        await commands.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            foreach (var entry in await journal.AllAsync(cancel).ConfigureAwait(false))
            {
                if (Current(entry.Draft) != null) continue;
                // The crash may have come before the draft was told where it stands.
                if (entry.Stage is Stage.Queued or Stage.Scheduled) await MarkQuietlyAsync(entry.Draft, DraftState.Queued, entry.Token).ConfigureAwait(false);
                if (entry.Stage == Stage.Failed && await drafts.GetAsync(entry.Draft, cancel).ConfigureAwait(false) is { } unsent && InOutbox(unsent))
                    await MarkQuietlyAsync(entry.Draft, DraftState.Failed, problem: entry.Problem).ConfigureAwait(false);
                Launch(entry);
                if (entry.Stage == Stage.Failed) await TidyAsync(entry).ConfigureAwait(false);
            }
            foreach (var draft in await drafts.AllAsync(cancel).ConfigureAwait(false))
            {
                if (!InOutbox(draft)) continue;
                if (await journal.FindAsync(draft.Id, cancel).ConfigureAwait(false) != null) continue;
                // Without a journal entry a queued draft was being cancelled. One that was already on its way has to be looked up.
                if (draft.State == DraftState.Queued || draft.Token == null) { await MarkQuietlyAsync(draft.Id, DraftState.Editing).ConfigureAwait(false); continue; }
                var (to, cc, bcc) = Envelope(draft);
                var now = clock.GetUtcNow();
                var (entry, added) = await journal.AddAsync(new Entry(draft.Id, draft.Account, draft.Token, Fingerprint(draft), Stage.Checking, now, now,
                    draft.DeferUntil, to.Length + cc.Length + bcc.Length, null, 0), cancel).ConfigureAwait(false);
                if (added) Launch(entry);
            }
        }
        finally { commands.Release(); }
    }

    static bool InOutbox(Draft draft) => draft.State is DraftState.Queued or DraftState.Sending or DraftState.Checking;

    // ---- One message on its way ----

    void Launch(Entry entry)
    {
        var item = new Item(entry);
        lock (items)
        {
            if (disposed) return; // The journal has it. The next start continues.
            if (items.TryGetValue(entry.Draft, out var old)) { old.Stopped = true; old.Wake(); }
            items[entry.Draft] = item;
        }
        switch (entry.Stage)
        {
            case Stage.Queued: Waiting(item); break;
            case Stage.Scheduled: Report(item, DraftState.Queued, "Scheduled", true, entry.Defer, true); break;
            case Stage.Failed: Report(item, DraftState.Failed, entry.Problem ?? "This message wasn't sent.", true); return;
            default: Report(item, DraftState.Checking, Unsure, false); break;
        }
        lock (items) if (!disposed) item.Pump = Task.Run(() => PumpAsync(item));
    }

    const string Unsure = "Checking whether this was sent";

    async Task PumpAsync(Item item)
    {
        while (!item.Stopped)
        {
            int seen = item.Wakes;
            try
            {
                if (!await StepAsync(item).ConfigureAwait(false)) return;
            }
            catch (Exception) when (closing.IsCancellationRequested) { return; }
            catch (Exception)
            {
                // The disk or the draft store failed. The journal still says where this message stands, so the same step is safe to repeat.
                item.BackOff(clock.GetUtcNow(), seen);
            }
        }
    }

    /// <summary>Takes one step from where the journal says the message stands. False ends the pump.</summary>
    async Task<bool> StepAsync(Item item)
    {
        var entry = item.Entry;
        await UntilAsync(item, entry.Stage switch
        {
            Stage.Queued => entry.Release, Stage.Scheduled => entry.Defer ?? entry.Queued, _ => DateTimeOffset.MinValue
        }).ConfigureAwait(false);
        if (item.Stopped) return false;
        switch (entry.Stage)
        {
            case Stage.Queued:
                if (!await ConnectedAsync(item).ConfigureAwait(false)) return false;
                if (Held(entry) && clock.GetUtcNow() - entry.Release > Late)
                    return await FailAsync(item, $"This email was to go out on {TimeZoneInfo.ConvertTime(entry.Release, clock.LocalTimeZone):f}, and Correspo wasn't open then. Send it now, or choose another time.").ConfigureAwait(false);
                return await SubmitAsync(item).ConfigureAwait(false);
            case Stage.Sending: return await MoveAsync(item, Stage.Checking).ConfigureAwait(false);
            case Stage.Checking: return await ConnectedAsync(item).ConfigureAwait(false) && await ResolveAsync(item).ConfigureAwait(false);
            case Stage.Scheduled: return await ConnectedAsync(item).ConfigureAwait(false) && await ReleasedAsync(item).ConfigureAwait(false);
            case Stage.Sent:
                await FinishAsync(item).ConfigureAwait(false);
                return false;
            default: return false;
        }
    }

    async Task<bool> MoveAsync(Item item, Stage stage, string? problem = null)
    {
        if (await journal.MoveAsync(item.Entry, stage, problem).ConfigureAwait(false) is not { } moved) return false;
        item.Entry = moved;
        return true;
    }

    /// <summary>Waits for a moment and for any back-off to pass. Short naps keep the wait right when the computer sleeps or its clock is corrected.</summary>
    async Task UntilAsync(Item item, DateTimeOffset moment)
    {
        while (!item.Stopped)
        {
            var (signal, notBefore) = item.Watch();
            var left = (moment > notBefore ? moment : notBefore) - clock.GetUtcNow();
            if (left <= TimeSpan.Zero) return;
            await NapAsync(signal, left).ConfigureAwait(false);
        }
    }

    async Task NapAsync(Task signal, TimeSpan time)
    {
        using var awake = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        // Rounded up, because a timer that fires a fraction early would spin.
        var nap = TimeSpan.FromMilliseconds(Math.Ceiling(Math.Min(time.TotalMilliseconds, 60_000)));
        await Task.WhenAny(signal, Task.Delay(nap, clock, awake.Token)).ConfigureAwait(false);
        await awake.CancelAsync().ConfigureAwait(false);
        closing.Token.ThrowIfCancellationRequested();
    }

    /// <summary>Holds back while the mail service is out of reach. A missed connection event only costs the length of one nap.</summary>
    async Task<bool> ConnectedAsync(Item item)
    {
        while (!item.Stopped)
        {
            var (signal, _) = item.Watch();
            if (provider.ConnectionOf(item.Entry.Account) == Connection.Online) return true;
            if (item.Entry.Stage == Stage.Queued) Waiting(item);
            await NapAsync(signal, Delay(4)).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>Hands the message over. Called only when the service certainly doesn't have this token.</summary>
    async Task<bool> SubmitAsync(Item item)
    {
        SubmitResult result;
        await slots.WaitAsync(closing.Token).ConfigureAwait(false);
        try
        {
            var entry = item.Entry;
            int seen = item.Wakes;
            var draft = await drafts.GetAsync(entry.Draft, closing.Token).ConfigureAwait(false);
            if (draft == null)
            {
                if (await journal.RemoveAsync(entry).ConfigureAwait(false))
                    Drop(entry, new SendProgress(entry.Draft, DraftState.Editing, "Not sent, because the draft was discarded", false));
                return false;
            }
            if (Fingerprint(draft) != entry.Fingerprint) return await FailAsync(item, "This draft changed after you sent it, so it was held back. Check it and send it again.").ConfigureAwait(false);

            if (entry.Stage == Stage.Queued && Objection != null && await Objection(entry.Draft).ConfigureAwait(false) is { } no) return await FailAsync(item, no).ConfigureAwait(false);
            if (rules.CannotSend is { } reason) return await FailAsync(item, reason).ConfigureAwait(false);

            Account? account;
            try
            {
                var accounts = await provider.AccountsAsync(closing.Token).LetGo().WaitAsync(AskLimit, clock, closing.Token).ConfigureAwait(false);
                account = accounts.FirstOrDefault(a => a.Id == draft.Account);
            }
            catch (Exception) when (!closing.IsCancellationRequested)
            {
                item.BackOff(clock.GetUtcNow(), seen);
                if (entry.Stage == Stage.Queued) Waiting(item);
                return true;
            }
            if (account == null) return await FailAsync(item, "The account this message was written from isn't available any more.").ConfigureAwait(false);
            if (SendRules.Sender(draft, account) is { } wrong) return await FailAsync(item, wrong).ConfigureAwait(false);

            Submission submission;
            try { submission = await PrepareAsync(draft, account, entry).ConfigureAwait(false); }
            catch (MailException ex) { return await FailAsync(item, ex.Message).ConfigureAwait(false); }
            catch (Exception) when (!closing.IsCancellationRequested) { return await FailAsync(item, "This message couldn't be prepared for sending.").ConfigureAwait(false); }

            // From here on the service may know the token, and a cancellation that comes later has lost the race.
            if (item.Stopped || !await MoveAsync(item, Stage.Sending).ConfigureAwait(false)) return false;
            Report(item, DraftState.Sending, "Sending", false);
            await MarkQuietlyAsync(entry.Draft, DraftState.Sending, entry.Token).ConfigureAwait(false);
            result = await HandOverAsync(item, submission).ConfigureAwait(false);
        }
        finally { slots.Release(); }

        switch (result.Outcome)
        {
            case SubmitOutcome.Accepted: return await AcceptedAsync(item).ConfigureAwait(false);
            case SubmitOutcome.Rejected: return await FailAsync(item, Refusal(result.Message)).ConfigureAwait(false);
            default:
                await UncertainAsync(item).ConfigureAwait(false);
                return true;
        }
    }

    static string Refusal(string? reason) => string.IsNullOrWhiteSpace(reason) ? "The mail service refused this message." : reason;

    async Task<SubmitResult> HandOverAsync(Item item, Submission submission)
    {
        // Large messages get more time. One that is cut off before its end would only begin again.
        var limit = new CancellationTokenSource(SubmitLimit + TimeSpan.FromSeconds(submission.Mime.Length / Slowest), clock);
        var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, closing.Token);
        Task<SubmitResult> task;
        try { task = provider.SubmitAsync(submission, either.Token); }
        catch (Exception ex) { task = Task.FromException<SubmitResult>(ex); }
        item.Handover = task;
        After(task, t => { _ = t.Exception; either.Dispose(); limit.Dispose(); });
        try { return await task.WaitAsync(either.Token).ConfigureAwait(false); }
        catch (MailException ex) when (Refused(ex.Error)) { return new SubmitResult(SubmitOutcome.Rejected, ex.Message); }
        catch (Exception) when (!closing.IsCancellationRequested)
        {
            // A provider that ignores the time limit keeps running. Its answer still counts whenever it comes.
            if (!task.IsCompleted) After(task, _ => item.Wake());
            return new SubmitResult(SubmitOutcome.Unknown);
        }
    }

    static void After(Task<SubmitResult> task, Action<Task<SubmitResult>> then) =>
        _ = task.ContinueWith(then, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

    static bool Refused(MailError error) =>
        error is MailError.Rejected or MailError.TooLarge or MailError.AccessDenied or MailError.Invalid or MailError.NotSupported or MailError.ReadOnly or MailError.NotFound;

    /// <summary>The first look is immediate. Later ones wait longer and longer.</summary>
    async Task UncertainAsync(Item item)
    {
        if (item.Entry.Stage != Stage.Checking && !await MoveAsync(item, Stage.Checking).ConfigureAwait(false)) return;
        Report(item, DraftState.Checking, Unsure, false);
        await MarkQuietlyAsync(item.Entry.Draft, DraftState.Checking, item.Entry.Token).ConfigureAwait(false);
        if (++item.Doubts > 1) item.BackOff(clock.GetUtcNow(), item.Wakes);
    }

    /// <summary>Finds out what became of a token that may have been handed over, and repeats the submission only when the service has never seen it.</summary>
    async Task<bool> ResolveAsync(Item item)
    {
        int seen = item.Wakes;
        bool settled = item.Handover is null or { IsCompleted: true };
        if (item.Handover is { IsCompletedSuccessfully: true, Result: { Outcome: not SubmitOutcome.Unknown } late })
            return late.Outcome == SubmitOutcome.Accepted ? await AcceptedAsync(item).ConfigureAwait(false) : await FailAsync(item, Refusal(late.Message)).ConfigureAwait(false);

        if (item.Went) return await AcceptedAsync(item).ConfigureAwait(false);

        SubmissionState state;
        try { state = await AskAsync(item.Entry).ConfigureAwait(false); }
        catch (Exception) when (!closing.IsCancellationRequested) { item.BackOff(clock.GetUtcNow(), seen); return true; }
        switch (state)
        {
            case SubmissionState.Accepted: return await AcceptedAsync(item).ConfigureAwait(false);
            case SubmissionState.Rejected: return await FailAsync(item, Refusal(null)).ConfigureAwait(false);
            case SubmissionState.NotFound when settled: return await SubmitAsync(item).ConfigureAwait(false);
            default: // Still on its way, so "not found" may yet change.
                if (settled && state == SubmissionState.Pending && clock.GetUtcNow() - item.Entry.Release > Patience) Report(item, DraftState.Checking, "Nobody can tell whether this was sent", false, open: true);
                item.BackOff(clock.GetUtcNow(), seen); return true;
        }
    }

    Task<SubmissionState> AskAsync(Entry entry) =>
        provider.SubmissionAsync(entry.Account, entry.Token, closing.Token).LetGo().WaitAsync(AskLimit, clock, closing.Token);

    async Task<bool> AcceptedAsync(Item item)
    {
        item.Recovered();
        bool later = item.Entry.Defer > clock.GetUtcNow();
        if (!await MoveAsync(item, later ? Stage.Scheduled : Stage.Sent).ConfigureAwait(false)) return false;
        if (!later) return true;
        await MarkQuietlyAsync(item.Entry.Draft, DraftState.Queued, item.Entry.Token).ConfigureAwait(false);
        Report(item, DraftState.Queued, "Scheduled", true, item.Entry.Defer, true);
        return true;
    }

    /// <summary>At its time a scheduled message counts as sent only if the service still has it. It may have been withdrawn there.</summary>
    async Task<bool> ReleasedAsync(Item item)
    {
        int seen = item.Wakes;
        await item.Turn.WaitAsync(closing.Token).ConfigureAwait(false);
        try
        {
            if (item.Stopped) return false;
            SubmissionState state;
            try { state = await provider.ReleasedAsync(item.Entry.Account, item.Entry.Token, item.Entry.Defer ?? item.Entry.Queued, closing.Token).LetGo().WaitAsync(AskLimit, clock, closing.Token).ConfigureAwait(false); }
            catch (Exception) when (!closing.IsCancellationRequested) { item.BackOff(clock.GetUtcNow(), seen); return true; }
            if (state == SubmissionState.Pending) { item.BackOff(clock.GetUtcNow(), seen); return true; }
            return state switch
            {
                SubmissionState.Accepted => await MoveAsync(item, Stage.Sent).ConfigureAwait(false),
                SubmissionState.Rejected => await FailAsync(item, Refusal(null)).ConfigureAwait(false),
                _ => await FailAsync(item, "The mail service no longer has this scheduled message, so it wasn't sent.").ConfigureAwait(false)
            };
        }
        finally { item.Turn.Release(); }
    }

    async Task<bool> FailAsync(Item item, string reason)
    {
        if (!await MoveAsync(item, Stage.Failed, reason).ConfigureAwait(false)) return false;
        await MarkQuietlyAsync(item.Entry.Draft, DraftState.Failed, problem: reason).ConfigureAwait(false);
        Report(item, DraftState.Failed, reason, true);
        return false;
    }

    async Task FinishAsync(Item item)
    {
        var entry = item.Entry;
        while (await drafts.GetAsync(entry.Draft, closing.Token).ConfigureAwait(false) is { } draft)
        {
            if (Fingerprint(draft) != entry.Fingerprint)
            {
                // Someone kept writing while it went out. That text exists nowhere else, so it stays.
                await MarkAsync(entry.Draft, DraftState.Editing, problem: "An earlier version of this draft was sent. These later changes were not.").ConfigureAwait(false);
                break;
            }
            // Saved from exactly the revision that was compared, so words typed in this instant raise a conflict instead of vanishing.
            try { await drafts.SaveAsync(draft with { State = DraftState.Sent, Token = entry.Token, Problem = null }, CancellationToken.None).ConfigureAwait(false); }
            catch (MailException ex) when (ex.Error == MailError.Conflict) { continue; }
            await drafts.DiscardAsync(entry.Draft, CancellationToken.None).ConfigureAwait(false);
        }
        await journal.RemoveAsync(entry).ConfigureAwait(false);
        Drop(entry, new SendProgress(entry.Draft, DraftState.Sent, $"Accepted for delivery to {entry.Recipients} {(entry.Recipients == 1 ? "recipient" : "recipients")}", false));
    }

    // ---- The message itself ----

    static (MailAddress[] To, MailAddress[] Cc, MailAddress[] Bcc) Envelope(Draft draft)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        MailAddress[] Once(IEnumerable<MailAddress> people) => people.Where(p => seen.Add(p.Address)).ToArray();
        return (Once(draft.To), Once(draft.Cc), Once(draft.Bcc));
    }

    /// <summary>Built only from the draft and the token, so repeating a submission repeats the same message.</summary>
    async Task<Submission> PrepareAsync(Draft draft, Account account, Entry entry)
    {
        var (to, cc, bcc) = Envelope(draft);
        var files = new List<(DraftAttachment, byte[])>();
        foreach (var a in SendRules.Travelling(draft)) // A shared file has no bytes. The encoder writes its link into the text.
            files.Add((a with { SourcePath = null }, a.Kind == AttachmentKind.CloudLink ? [] : await drafts.ReadAsync(a, closing.Token).ConfigureAwait(false)));
        var identity = account.Identities.FirstOrDefault(i => i.Address.Same(draft.From.Address) && i.SharedMailbox == draft.SharedMailbox)
            ?? account.Identities.FirstOrDefault(i => i.Address.Same(draft.From.Address));
        var domain = draft.From.Domain;
        var id = $"<{entry.Token}@{(domain.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') ? domain : "correspo.invalid")}>";
        var mime = formats.Encode(new OutgoingMessage
        {
            From = draft.From, Sender = identity is { OnBehalf: true } ? account.Address : null, To = to, Cc = cc, Subject = draft.Subject, Html = draft.Html,
            Format = draft.Format, InternetMessageId = id, InReplyTo = draft.InReplyTo, References = draft.References,
            // A scheduled message is as old as the moment it goes out.
            Date = TimeZoneInfo.ConvertTime(entry.Defer > entry.Queued ? entry.Defer.Value : entry.Queued, clock.LocalTimeZone), Importance = draft.Importance, Sensitivity = draft.Sensitivity,
            ReadReceipt = draft.ReadReceipt, DeliveryReceipt = draft.DeliveryReceipt, Attachments = files, Signature = draft.Sealed
        });
        if (mime.Length > SendRules.MessageLimit) throw new MailException(MailError.TooLarge, "This message is too large to send. Remove an attachment or share a link instead.");
        return new Submission(draft.Account, entry.Token, draft.From, to, cc, bcc, mime, id, entry.Defer > clock.GetUtcNow() ? entry.Defer : null, draft.SharedMailbox);
    }

    /// <summary>What the recipient would get. State, revision and times don't count, so the outbox's own notes on the draft leave it unchanged.</summary>
    internal static string Fingerprint(Draft draft) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        draft with { State = DraftState.Editing, Problem = null, Token = null, Revision = 0, Created = default, Updated = default }, DraftStore.Json)));

    // ---- Telling others ----

    /// <summary>Notes the state on the draft for the rest of the application. Null when the draft is gone.</summary>
    async Task<Draft?> MarkAsync(Guid id, DraftState state, string? token = null, string? problem = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (await drafts.GetAsync(id, CancellationToken.None).ConfigureAwait(false) is not { } draft) return null;
            if (draft.State == state && draft.Token == token && draft.Problem == problem) return draft;
            try { return await drafts.SaveAsync(draft with { State = state, Token = token, Problem = problem }, CancellationToken.None).ConfigureAwait(false); }
            catch (MailException ex) when (ex.Error == MailError.Conflict && attempt < 10) { } // An autosave got in between.
        }
    }

    /// <summary>For notes that must not get in the way of sending. The journal already holds the truth.</summary>
    async Task MarkQuietlyAsync(Guid id, DraftState state, string? token = null, string? problem = null)
    {
        try { await MarkAsync(id, state, token, problem).ConfigureAwait(false); }
        catch (Exception ex) when (ex is MailException or ObjectDisposedException) { }
    }

    void Waiting(Item item)
    {
        if (Held(item.Entry) && item.Entry.Release > clock.GetUtcNow()) Report(item, DraftState.Queued, "Scheduled", true, item.Entry.Defer, true, true); else Hold(item);
    }
    void Hold(Item item) => Report(item, DraftState.Queued, provider.ConnectionOf(item.Entry.Account) switch
    {
        Connection.Online => "Waiting to send",
        Connection.SignInRequired => "Waiting for you to sign in",
        _ => "Waiting for a connection"
    }, true, item.Entry.Release > clock.GetUtcNow() ? item.Entry.Release : null);

    void Report(Item item, DraftState state, string message, bool canCancel, DateTimeOffset? due = null, bool scheduled = false, bool here = false, bool open = false)
    {
        var progress = new SendProgress(item.Entry.Draft, state, message, canCancel, due, scheduled, here, open);
        lock (items)
        {
            if (item.Stopped || item.Last == progress) return;
            item.Last = progress;
            lock (events) events.Enqueue(progress);
        }
        Tell();
    }

    void Raise(SendProgress progress)
    {
        lock (events) events.Enqueue(progress);
        Tell();
    }

    /// <summary>One thread at a time delivers, so listeners see events in the order they happened. No lock is held while they run.</summary>
    void Tell()
    {
        while (true)
        {
            SendProgress next;
            lock (events)
            {
                if (telling || !events.TryDequeue(out next!)) return;
                telling = true;
            }
            foreach (var listener in Progress?.GetInvocationList() ?? [])
                try { ((Action<SendProgress>)listener)(next); }
                catch (Exception) { } // A listener's fault must not stop a message halfway.
            lock (events) telling = false;
        }
    }

    Item? Current(Guid draft) { lock (items) return items.GetValueOrDefault(draft); }

    /// <summary>Lets go of a message. Its last event is lined up in the same instant, so nothing can be said about it afterwards.</summary>
    void Drop(Entry entry, SendProgress? last = null)
    {
        lock (items)
        {
            if (!items.TryGetValue(entry.Draft, out var item) || item.Entry.Token != entry.Token) return;
            items.Remove(entry.Draft);
            item.Stopped = true;
            item.Wake();
            if (last != null) lock (events) events.Enqueue(last);
        }
        Tell();
    }

    void OnDraftChanged(Guid id)
    {
        if (Current(id) is { Last.State: DraftState.Failed } item) _ = TidyAsync(item.Entry);
    }

    /// <summary>A failed message leaves the queue once the user discards its draft or goes back to editing it.</summary>
    async Task TidyAsync(Entry entry)
    {
        try
        {
            if (await drafts.GetAsync(entry.Draft, closing.Token).ConfigureAwait(false) is not (null or { State: DraftState.Editing })) return;
            if (await journal.RemoveAsync(entry).ConfigureAwait(false)) Drop(entry, new SendProgress(entry.Draft, DraftState.Editing, "Returned to Drafts", false));
        }
        catch (Exception ex) when (ex is MailException or OperationCanceledException or ObjectDisposedException) { } // Still listed. The next start looks again.
    }

    void OnConnection(Connection connection)
    {
        if (connection != Connection.Online) return;
        Item[] all;
        lock (items) all = [.. items.Values];
        foreach (var item in all) item.Wake();
    }

    public void Dispose()
    {
        Task[] pumps;
        lock (items)
        {
            if (disposed) return;
            disposed = true;
            pumps = items.Values.Select(i => i.Pump).ToArray();
        }
        closing.Cancel();
        provider.ConnectionChanged -= OnConnection;
        drafts.Changed -= OnDraftChanged;
        // Pumps stop at once unless a listener is waiting for the thread that is disposing us. The journal covers whatever is cut short.
        Task.WaitAll(pumps, TimeSpan.FromSeconds(3));
        journal.Dispose();
    }
}
