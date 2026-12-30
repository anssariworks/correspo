using System.Security.Cryptography;
using System.Text;

namespace Correspo.Outgoing;

/// <summary>What happened to a draft on another device.</summary>
public enum DraftTurn
{
    /// <summary>It was changed there and here. The one from here is the draft, and the other one lies in Deleted Items.</summary>
    Both,
    /// <summary>It was sent there. What was written here since stays here as a draft of its own.</summary>
    Sent,
    /// <summary>It was thrown away there. What was written here since stays here.</summary>
    Deleted,
    /// <summary>It is nowhere in the mailbox any more, so it may have been sent there. What was written here stays here.</summary>
    Missing,
    /// <summary>It is nowhere in the mailbox any more, and here it lies in the bin.</summary>
    Vanished,
    /// <summary>It was sent or thrown away here, and what somebody had written there lies in Deleted Items.</summary>
    Parted
}
/// <summary>Something about a draft that its writer should hear of.</summary>
/// <param name="Goes">Nothing new was written in it here, so it leaves this PC as well once it is closed.</param>
public sealed record DraftNews(Guid Draft, string Subject, DraftTurn Turn, bool Goes = false);

/// <summary>
/// Keeps the drafts of this PC in the Drafts folder of their mailbox as well, so that one can be finished on a phone or in Outlook, and takes over what was changed there. The draft on this PC is saved first and
/// never waits for any of this. It looks at a draft when that has rested for a moment or when the mailbox says that its copy changed. Between those times it does nothing.
/// There is one draft in the mailbox for each one here. What the service does to it by itself is no change (<see cref="DraftWords"/>). Words that somebody wrote elsewhere are never lost: when they have to give way to the
/// ones from here, they go to Deleted Items. And whatever isn't a draft any more, because it was sent, isn't touched.
/// </summary>
public sealed class OnlineDrafts : IAsyncDisposable
{
    /// <summary>How long a draft has to rest before it is put into the mailbox. Undoing a discard is possible for about as long.</summary>
    internal TimeSpan Quiet { get; set; } = TimeSpan.FromSeconds(10);
    internal TimeSpan Soon { get; set; } = TimeSpan.FromSeconds(1);
    /// <summary>How long a draft with more than this many bytes of files rests while somebody writes in it.</summary>
    internal TimeSpan Rest { get; set; } = TimeSpan.FromMinutes(10);
    internal const long Heavy = 2_000_000;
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
    /// <summary>When each draft was last put into the mailbox.</summary>
    readonly Dictionary<Guid, DateTimeOffset> stored = [];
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
                await LearnAsync().ConfigureAwait(false); await drafts.TidySaidAsync(closing.Token).ConfigureAwait(false);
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
        // What Correspo itself has just put there comes back as a change, too. A draft that is to be looked at anyway keeps its time to rest.
        foreach (var key in change.Added.Concat(change.Updated)) if (mine.TryGetValue(key, out var id)) lock (gate) if (!due.ContainsKey(id)) Plan(id, Soon, false);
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
        // It waits for its time here or at the service, and nobody should find it among the drafts on another device and send it once more. Taken back, it goes there again.
        if (draft is { State: DraftState.Queued or DraftState.Sending or DraftState.Checking, DeferUntil: not null }) { if (copy != null) await PartAsync(copy, true, cancel, draft).ConfigureAwait(false); return; }
        // On its way out. It is looked at again when that is settled.
        if (draft.State is not (DraftState.Editing or DraftState.Failed) || mailbox.Provider.ServiceOf(draft.Account) is not IDraftFolder folder || mailbox.Accounts.FirstOrDefault(a => a.Id == draft.Account) is not { } account) return;
        // Written from another account now. The copy in the first mailbox goes, as it does when a draft is sent.
        if (copy != null && copy.Account != draft.Account) { await PartAsync(copy, true, cancel).ConfigureAwait(false); copy = null; }
        bool open = Open?.Invoke(id) == true;
        if (copy == null && (Wanted?.Invoke() == false || !Worth(draft, open))) return;
        if (copy?.Old != null) copy = await TidyAsync(copy, folder, null, cancel).ConfigureAwait(false);

        string print = copy?.Revision == draft.Revision && copy.Print.Length > 0 ? copy.Print : Outbox.Fingerprint(draft); bool changed = copy?.Id == null || print != copy.Print;
        if (changed) { lock (gate) if (refused.TryGetValue(id, out var no) && no.Revision == draft.Revision) return; }
        else if (!await DoubtfulAsync(copy!, cancel).ConfigureAwait(false)) return;
        Reachable(draft.Account);

        // One that was on its way when Correspo stopped or the line broke. Arrived whole, it is the copy. Otherwise whatever arrived of it is taken away, and the draft goes there once more.
        if (copy?.Next is { } lost)
        {
            if ((await folder.DraftAsync(draft.Account, null, lost, cancel).ConfigureAwait(false)).Draft is { } stray)
            {
                if (copy.NextPrint == print && await SimilarAsync(stray, draft, account, cancel).ConfigureAwait(false)) { await ArriveAsync(copy, stray, draft, lost, print, copy, cancel).ConfigureAwait(false); return; }
                await BinAsync(folder, stray.Header.Key, cancel).ConfigureAwait(false);
            }
            await drafts.NoteAsync(copy = copy with { Next = null, NextPrint = null }, cancel).ConfigureAwait(false);
        }
        var (there, fate) = copy?.Id == null ? default : await folder.DraftAsync(draft.Account, copy.Id, copy.Mark, cancel).ConfigureAwait(false);
        bool same = there != null && await SameAsync(copy!, there, cancel).ConfigureAwait(false);
        if (!changed)
        {
            if (same) { Settle(id); if (there!.Header.Stamp != copy!.Stamp || there.Header.Key.Id != copy.Id) await NoteAsync(copy with { Id = there.Header.Key.Id, Stamp = there.Header.Stamp, Words = there.Words, Held = there.Files }, cancel).ConfigureAwait(false); return; }
            // It is looked at again as soon as it is closed. That it was sent is said at once, before it goes out a second time.
            // One that Send was pressed on stays until its writer has decided. Otherwise an email that was held back would be neither sent nor anywhere to be found.
            if (open || there == null && draft.State == DraftState.Failed) { lock (gate) doubted.Add(id); if (there == null) await TellAsync(draft, fate, cancel, draft.State == DraftState.Editing).ConfigureAwait(false); return; }
            if (there != null)
            {
                var next = await planner.ContinueAsync(there.Header, account, draft, cancel).ConfigureAwait(false);
                // Fetching it took a moment, and somebody may have opened the draft in the meantime.
                if (Open?.Invoke(id) == true) { lock (gate) doubted.Add(id); return; }
                await drafts.SaveAsync(next, saved => Linked(there, saved, copy!.Mark), cancel, there.Header.Date).ConfigureAwait(false);
                Settle(id); await LearnAsync().ConfigureAwait(false); return;
            }
            // Asking took a moment as well. Whatever was written in it since is only here.
            if (Open?.Invoke(id) == true || (await drafts.GetAsync(id, cancel).ConfigureAwait(false))?.Revision != draft.Revision) { lock (gate) doubted.Add(id); Plan(id, Soon, false); return; }
            // Sent or thrown away elsewhere.
            // The mailbox still has it, and there it can be found. Otherwise the only copy left is the one in the bin here, and somebody has to be told. Brought back from there it may be a second message, so sending it asks first.
            // This is said before the copy is forgotten: whoever finds no copy any more has to find the reason.
            if (fate == DraftFate.Gone) await drafts.SayAsync(id, DraftTurn.Missing, true, cancel).ConfigureAwait(false);
            await drafts.DiscardAsync(id, cancel).ConfigureAwait(false); await ForgetAsync(id, cancel).ConfigureAwait(false);
            if (fate != DraftFate.Gone) await drafts.UnsayAsync(id, cancel).ConfigureAwait(false);
            if (fate == DraftFate.Gone) News?.Invoke(new(id, draft.Subject, DraftTurn.Vanished));
            return;
        }
        if (copy?.Id != null && there == null)
        {
            // It isn't a draft there any more, so there is nothing to replace, and what became of it is left alone. The words from here stay as a draft of their own.
            await TellAsync(draft, fate, cancel).ConfigureAwait(false); await ForgetAsync(id, cancel).ConfigureAwait(false); copy = null;
            if (Wanted?.Invoke() == false) return;
        }
        // The words that are there may be the ones from here, when only the note about them was lost.
        if (there != null && !same && await SimilarAsync(there, draft, account, cancel).ConfigureAwait(false)) { await NoteAsync(Linked(there, draft, copy!.Mark, await LeavingAsync(draft, cancel).ConfigureAwait(false)), cancel).ConfigureAwait(false); Settle(id); return; }
        // Somebody wrote in it there and here. The one from here is the draft from now on. The other one goes where it can be found, once this one has arrived.
        bool both = there != null && !same;
        // On an ordinary server a draft that was changed has a number of its own.
        if (there != null) copy = copy! with { Id = there.Header.Key.Id };
        // A service that can't change a draft stores it whole every time. With large files in it that happens now and then, and when the draft is closed.
        if (open && there != null && !folder.Replaces && draft.Attachments.Sum(a => a.Size) > Heavy)
        {
            TimeSpan wait; lock (gate) wait = stored.TryGetValue(id, out var when) ? when + Rest - clock.GetUtcNow() : TimeSpan.Zero;
            if (wait > TimeSpan.Zero) { Plan(id, wait, false); return; }
        }
        await PutAsync(folder, draft, account, copy ?? new(id, draft.Account), both ? null : there, print, cancel).ConfigureAwait(false);
    }

    /// <summary>Says once that another device sent this draft or threw it away while it is being written on here. It stays with the draft, also after Correspo was closed.</summary>
    async Task TellAsync(Draft draft, DraftFate fate, CancellationToken cancel, bool goes = false)
    {
        if (fate == DraftFate.Here) return;
        var turn = fate switch { DraftFate.Sent => DraftTurn.Sent, DraftFate.Deleted => DraftTurn.Deleted, _ => DraftTurn.Missing };
        if (await drafts.SayAsync(draft.Id, turn, false, cancel).ConfigureAwait(false)) News?.Invoke(new(draft.Id, draft.Subject, turn, goes));
    }
    /// <summary>Whether this draft was sent or thrown away on another device and has no new words here, so that closing it lets it go.</summary>
    public async Task<bool> GoesAsync(Guid id)
    {
        lock (gate) if (!doubted.Contains(id)) return false;
        try
        {
            return (await drafts.SaidAsync(id, closing.Token).ConfigureAwait(false))?.Turn is DraftTurn.Sent or DraftTurn.Deleted or DraftTurn.Missing && await drafts.CopyAsync(id, closing.Token).ConfigureAwait(false) is { } copy
                && await drafts.GetAsync(id, closing.Token).ConfigureAwait(false) is { State: DraftState.Editing } draft && Outbox.Fingerprint(draft) == copy.Print;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { return false; }
    }
    /// <summary>What happened to this draft on another device and nobody has read yet.</summary>
    public async Task<DraftTurn?> UnreadAsync(Guid id) { try { return await drafts.SaidAsync(id, closing.Token).ConfigureAwait(false) is { Seen: false } said ? said.Turn : null; } catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { return null; } }
    public Task ReadAsync(Guid id) => drafts.SeenAsync(id, CancellationToken.None);
    /// <summary>Its writer knows what became of it elsewhere and sends it from here all the same.</summary>
    public async Task ReleaseAsync(Guid id) { await drafts.UnsayAsync(id, CancellationToken.None).ConfigureAwait(false); await ForgetAsync(id, CancellationToken.None).ConfigureAwait(false); }
    /// <summary>What became of this draft on another device, asked before it is sent from here. When nobody can tell in time, it counts as the draft it is.</summary>
    public async Task<DraftFate> FateAsync(Guid id, TimeSpan most)
    {
        try
        {
            for (string? asked = null; ;)
            {
                // In this order. What Correspo finds out in the background is said first and the copy forgotten afterwards, so no copy and nothing said means that there was none.
                var note = await drafts.CopyAsync(id, closing.Token).ConfigureAwait(false);
                if ((await drafts.SaidAsync(id, closing.Token).ConfigureAwait(false))?.Turn is (DraftTurn.Sent or DraftTurn.Missing) and var said) return said == DraftTurn.Sent ? DraftFate.Sent : DraftFate.Gone;
                if (note is not { Id: { } there } copy || mailbox.Provider.ServiceOf(copy.Account) is not IDraftFolder folder) return DraftFate.Here;
                if (there == asked) return DraftFate.Gone;
                Reachable(copy.Account);
                var fate = (await folder.DraftAsync(copy.Account, asked = there, copy.Mark, closing.Token).LetGo().WaitAsync(most, closing.Token).ConfigureAwait(false)).Fate; if (fate != DraftFate.Gone) return fate;
                // Correspo itself may be putting a newer copy in its place, or taking it away because the email waits for its time. Once that is done, the note about the copy says so.
                if (!await turn.WaitAsync(most, closing.Token).ConfigureAwait(false)) return DraftFate.Here; turn.Release(); lock (gate) Arm();
            }
        }
        catch (Exception ex) when (ex is MailException or TimeoutException or OperationCanceledException or ObjectDisposedException) { return DraftFate.Here; }
    }

    /// <summary>Asked right before an email leaves: what speaks against it. It may have been sent from the phone in the seconds since Send was pressed.</summary>
    public async Task<string?> ObjectionAsync(Guid id) => await FateAsync(id, TimeSpan.FromSeconds(6)).ConfigureAwait(false) switch
    {
        DraftFate.Sent => "It was sent from another device in the meantime, so it was not sent from here as well.",
        DraftFate.Gone => "It disappeared from your mailbox in the meantime, and may have been sent from another device. So it was not sent from here.",
        _ => null
    };

    /// <param name="there">What the new words may take the place of, because it is still what this PC put there. Null when it has to stay as it is until the new one has arrived.</param>
    async Task PutAsync(IDraftFolder folder, Draft draft, Account account, OnlineCopy copy, OnlineDraft? there, string print, CancellationToken cancel)
    {
        string domain = draft.From.Domain, mark = $"draft-{Guid.NewGuid():N}@{(domain.Length > 0 && domain.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') ? domain : "correspo.invalid")}", files = Files(draft);
        string? over = folder.Replaces && there != null && copy.Files == files ? there.Header.Key.Id : null; if (over != null) mark = copy.Mark;
        try
        {
            string words = await WordsAsync(draft, account, cancel).ConfigureAwait(false); var parcel = await PackAsync(draft, account, mark, cancel).ConfigureAwait(false);
            if (over == null) await drafts.NoteAsync(copy = copy with { Next = mark, NextPrint = print }, cancel).ConfigureAwait(false);
            var made = await folder.PutDraftAsync(parcel, over, cancel).ConfigureAwait(false);
            await ArriveAsync(copy, made, draft, made.Header.Key.Id == over ? copy.Mark : mark, print, there == null ? null : copy with { Stamp = there.Header.Stamp, Words = there.Words, Held = there.Files }, cancel, words).ConfigureAwait(false);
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
    /// <param name="own">What the one before it was like when it was still exactly what this PC had put there. Null when somebody had written in it.</param>
    async Task ArriveAsync(OnlineCopy before, OnlineDraft made, Draft draft, string mark, string print, OnlineCopy? own, CancellationToken cancel, string put = "")
    {
        var next = Linked(made, draft, mark, await LeavingAsync(draft, cancel).ConfigureAwait(false)) with { Print = print, Put = put, Old = before.Id is { } was && was != made.Header.Key.Id ? was : null };
        await NoteAsync(next, CancellationToken.None).ConfigureAwait(false); Settle(draft.Id); lock (gate) { refused.Remove(draft.Id); stored[draft.Id] = clock.GetUtcNow(); }
        if (next.Old == null || mailbox.Provider.ServiceOf(draft.Account) is not IDraftFolder folder) return;
        if (own == null) await BothAsync(draft.Id, draft.Subject, cancel).ConfigureAwait(false);
        await TidyAsync(next, folder, own, cancel).ConfigureAwait(false);
    }

    /// <summary>The draft was sent or thrown away here, so its copy goes too.</summary>
    /// <param name="waits">The draft, when it waits for its time. Sent from the phone before its copy could go, it would go out a second time, so that is said before the copy is forgotten.</param>
    async Task PartAsync(OnlineCopy copy, bool sent, CancellationToken cancel, Draft? waits = null)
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
        // Outlook, too, puts a discarded draft into Deleted Items.
        if (copy.Id != null)
        {
            var (other, fate) = await AwayAsync(folder, copy.Id, copy, sent, cancel).ConfigureAwait(false); if (other != null) News?.Invoke(new(copy.Draft, other.Subject, DraftTurn.Parted));
            if (waits != null && fate == DraftFate.Sent) await TellAsync(waits, fate, cancel).ConfigureAwait(false);
        }
        await ForgetAsync(copy.Draft, cancel).ConfigureAwait(false);
    }
    async Task BothAsync(Guid id, string subject, CancellationToken cancel) { await drafts.SayAsync(id, DraftTurn.Both, false, cancel).ConfigureAwait(false); News?.Invoke(new(id, subject, DraftTurn.Both)); }

    /// <param name="own">Null when the line broke before the old one could go. Somebody may have written in it since.</param>
    async Task<OnlineCopy> TidyAsync(OnlineCopy copy, IDraftFolder folder, OnlineCopy? own, CancellationToken cancel)
    {
        if (own == null) await BinAsync(folder, new(copy.Account, copy.Old!), cancel).ConfigureAwait(false);
        else if (await AwayAsync(folder, copy.Old!, own, true, cancel).ConfigureAwait(false) is { Other: { } other }) await BothAsync(copy.Draft, other.Subject, cancel).ConfigureAwait(false);
        copy = copy with { Old = null };
        await drafts.NoteAsync(copy, cancel).ConfigureAwait(false); return copy;
    }
    /// <summary>
    /// Takes one draft out of the mailbox, and only a draft: what was sent in the meantime is left alone. It is looked at in this very moment. One that is still word for word what this PC put there, and what this PC still
    /// has or has sent, leaves nothing behind. Everything else goes where it can be found.
    /// </summary>
    /// <returns>The draft, when it holds words from elsewhere, and what had become of it before.</returns>
    async Task<(MessageHeader? Other, DraftFate Fate)> AwayAsync(IDraftFolder folder, string id, OnlineCopy own, bool erase, CancellationToken cancel)
    {
        var (found, fate) = await folder.DraftAsync(own.Account, id, own.Mark, cancel).ConfigureAwait(false); if (found is not { } there) return (null, fate);
        bool mine = await SameAsync(own, there, cancel).ConfigureAwait(false); if (mine && erase) await ChangeAsync(new MailChange.Purge([there.Header.Key], new Dictionary<MessageKey, string> { [there.Header.Key] = there.Header.FolderId }), cancel).ConfigureAwait(false); else await MoveAsync(folder, there.Header.Key, cancel).ConfigureAwait(false);
        return (mine ? null : there.Header, fate);
    }
    /// <summary>A version whose turn to go was missed. It may hold words that are nowhere else.</summary>
    async Task BinAsync(IDraftFolder folder, MessageKey old, CancellationToken cancel)
    {
        if ((await folder.DraftAsync(old.Account, old.Id, "", cancel).ConfigureAwait(false)).Draft is { } there) await MoveAsync(folder, there.Header.Key, cancel).ConfigureAwait(false);
    }
    /// <summary>To Deleted Items. A mailbox without such a folder keeps it among the drafts.</summary>
    async Task MoveAsync(IDraftFolder folder, MessageKey key, CancellationToken cancel)
    {
        string? Place(FolderKind kind) => mailbox.Folders.FirstOrDefault(f => f.Account == key.Account && f.Kind == kind)?.Id;
        if (Place(FolderKind.Deleted) is not { } bin) return;
        await ChangeAsync(new MailChange.Move([key], bin), cancel).ConfigureAwait(false);
        // Where a draft keeps its id when it is sent, the phone may have sent this one in that very moment. Then it goes back to what was sent.
        if ((await folder.DraftAsync(key.Account, key.Id, "", cancel).ConfigureAwait(false)).Fate == DraftFate.Sent && Place(FolderKind.Sent) is { } sent) await ChangeAsync(new MailChange.Move([key], sent), cancel).ConfigureAwait(false);
    }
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

    /// <summary>Whether nobody has written in it since. Its words are compared with what the mailbox said right after the last save and with what was handed over then, because some services take a moment to show a change.</summary>
    async Task<bool> SameAsync(OnlineCopy copy, OnlineDraft there, CancellationToken cancel)
    {
        if (there.Header.Stamp == copy.Stamp && there.Header.Key.Id == copy.Id) return true;
        if (there.Words.Length == 0 || there.Words != copy.Words && there.Words != copy.Put) return false;
        // The same words, and files of the same names. Whether somebody put a newer file in the place of one, or the service only stored it anew, what is in them tells.
        return there.Files == copy.Held || copy.Parts.Length == 0 || await PartsAsync(there.Header.Key, cancel).ConfigureAwait(false) == copy.Parts;
    }
    /// <summary>What is in the files of a draft. An email that goes along as a file is written anew by some services, so only its name counts.</summary>
    static string Parts(Draft draft) => Parts(SendRules.Travelling(draft).Where(a => Kept(a.Kind, a.Name, a.ContentType)).Select(a => a.Sha256));
    /// <summary>The same for a draft as it is handed over, when a saved email in it loses its hidden recipients on the way.</summary>
    async Task<string> LeavingAsync(Draft draft, CancellationToken cancel)
    {
        var hashes = new List<string>();
        foreach (var a in SendRules.Travelling(draft).Where(a => Kept(a.Kind, a.Name, a.ContentType)))
        {
            if (!formats.MayHide(a.Name, a.ContentType)) { hashes.Add(a.Sha256); continue; }
            if (!leaving.TryGetValue(a.Sha256, out var hash)) { var bytes = await drafts.ReadAsync(a, cancel).ConfigureAwait(false); leaving[a.Sha256] = hash = Convert.ToHexString(SHA256.HashData(await Task.Run(() => formats.Leaving(a.Name, a.ContentType, bytes), cancel).ConfigureAwait(false))); }
            hashes.Add(hash);
        }
        return Parts(hashes);
    }
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> leaving = new(StringComparer.OrdinalIgnoreCase);
    static bool Kept(AttachmentKind kind, string name, string type) => kind == AttachmentKind.File && !name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) && !type.Equals("message/rfc822", StringComparison.OrdinalIgnoreCase);
    static string Parts(IEnumerable<string> hashes) => hashes.Select(h => h.ToLowerInvariant()).Order(StringComparer.Ordinal).ToArray() is { Length: > 0 } all ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', all))))[..24] : "";
    async Task<string> PartsAsync(MessageKey key, CancellationToken cancel)
    {
        var raw = await mailbox.Provider.ContentAsync(key, cancel).ConfigureAwait(false); var hashes = new List<string>();
        foreach (var a in formats.Read(key, raw).Attachments.Where(a => Kept(a.Kind, a.Name, a.ContentType))) hashes.Add(Convert.ToHexString(SHA256.HashData(formats.Attachment(raw, a.Id) ?? await mailbox.Provider.AttachmentAsync(key, a.Id, cancel).ConfigureAwait(false))));
        return Parts(hashes);
    }
    /// <summary>What a draft says once it is ready to leave. Links to files stand in its text by then, as they do for whoever reads it. Its files are only named for this, so a large one isn't read twice.</summary>
    async Task<string> WordsAsync(Draft draft, Account account, CancellationToken cancel)
    {
        var s = await PackAsync(draft, account, "same@correspo.invalid", cancel, named: true).ConfigureAwait(false); var said = formats.Read(new(s.Account, s.Token), new RawMessage { Mime = s.Mime });
        return DraftWords.Of(s.To, s.Cc, s.Bcc, draft.Subject, said.Html.Length > 0 ? said.Html : said.Text, said.Html.Length > 0, said.Attachments.Where(a => a.Listed).Select(a => a.Name));
    }
    /// <summary>A draft from elsewhere is found again by its own message id, if that is one that can be asked for.</summary>
    static string MarkOf(MessageHeader h) => h.InternetMessageId.Trim(' ', '<', '>') is { Length: > 5 and < 200 } id && id.Contains('@') && id.All(c => char.IsAsciiLetterOrDigit(c) || "@.-_+=$%!#".Contains(c)) ? id : "";
    static OnlineCopy Linked(OnlineDraft there, Draft draft, string mark, string? parts = null) => new(draft.Id, draft.Account, there.Header.Key.Id, mark, there.Header.Stamp, there.Words, draft.Revision, Outbox.Fingerprint(draft), Files(draft), Held: there.Files, Parts: parts ?? Parts(draft));
    /// <summary>Whether the index gives a reason to ask the mailbox. After a start, a copy it doesn't know may have gone in the meantime.</summary>
    async Task<bool> DoubtfulAsync(OnlineCopy copy, CancellationToken cancel)
    {
        lock (gate) if (doubted.Contains(copy.Draft)) return true;
        return await mailbox.HeaderAsync(new(copy.Account, copy.Id!), cancel).ConfigureAwait(false) is not { } header ? fresh
            : header.Stamp != copy.Stamp || mailbox.Folders.FirstOrDefault(f => f.Account == copy.Account && f.Id == header.FolderId)?.Kind is var kind && (kind is FolderKind.Deleted or FolderKind.Junk or FolderKind.Sent || !header.Draft && kind != FolderKind.Drafts);
    }
    /// <summary>Whether the mailbox has these very words. Not every service tells them with the draft, so they are fetched then. That is only asked when the note about a save was lost, or before one version has to give way.</summary>
    async Task<bool> SimilarAsync(OnlineDraft there, Draft draft, Account account, CancellationToken cancel)
    {
        var h = there.Header; string here = await WordsAsync(draft, account, cancel).ConfigureAwait(false), parts = Parts(draft); if (there.Words == here) return parts.Length == 0 || await SameFilesAsync().ConfigureAwait(false);
        var said = formats.Read(h.Key, await mailbox.Provider.ContentAsync(h.Key, cancel).ConfigureAwait(false));
        return DraftWords.Of(h.To, h.Cc, h.Bcc, h.Subject, said.Html.Length > 0 ? said.Html : said.Text, said.Html.Length > 0, said.Attachments.Where(a => a.Listed).Select(a => a.Name)) == here && await SameFilesAsync().ConfigureAwait(false);
        async Task<bool> SameFilesAsync() { var far = await PartsAsync(h.Key, cancel).ConfigureAwait(false); return far == parts || far == await LeavingAsync(draft, cancel).ConfigureAwait(false); }
    }
    static string Files(Draft draft) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{draft.Format}|{draft.Sensitivity}|" + string.Join('|', SendRules.Travelling(draft).Where(a => a.Kind != AttachmentKind.CloudLink).Select(a => $"{a.Sha256}/{a.Name}/{a.Inline}/{a.ContentId}").Order(StringComparer.Ordinal)))))[..16];
    /// <summary>An answer that was only opened has a subject and people already, and nobody has written it.</summary>
    bool Worth(Draft d, bool open) => !(open && d.Revision <= 1) && (d.To.Count + d.Cc.Count + d.Bcc.Count > 0 || d.Subject.Trim().Length > 0 || d.Attachments.Any(a => !a.Inline) || formats.PlainText(d.Html).Trim().Length > 0);

    /// <param name="named">The files are left empty, because only their names matter.</param>
    async Task<Submission> PackAsync(Draft draft, Account account, string mark, CancellationToken cancel, bool named = false)
    {
        static MailAddress[] Whole(IEnumerable<MailAddress> list) => [.. list.Where(p => p.Address.Contains('@'))];
        var files = new List<(DraftAttachment, byte[])>();
        foreach (var a in SendRules.Travelling(draft)) files.Add((a with { SourcePath = null }, named || a.Kind == AttachmentKind.CloudLink ? [] : await drafts.ReadAsync(a, cancel).ConfigureAwait(false)));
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
            // Opening it is no change, so it keeps the time it was written at, and its place in the list.
            var draft = await drafts.SaveAsync(await planner.ContinueAsync(there.Header, account, null, cancel).ConfigureAwait(false), saved => Linked(there, saved, MarkOf(there.Header)), cancel, there.Header.Date).ConfigureAwait(false);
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
