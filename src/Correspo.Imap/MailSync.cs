using System.Runtime.CompilerServices;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;

namespace Correspo.Imap;

/// <summary>Where each Gmail message was last seen, so that opening one needs no search. A wrong entry costs a search and nothing else.</summary>
internal sealed class Whereabouts(TimeProvider clock)
{
    static readonly TimeSpan Patience = TimeSpan.FromMinutes(10), Pause = TimeSpan.FromHours(1);
    readonly Lock gate = new();
    readonly Dictionary<ulong, Position> known = [];
    readonly Dictionary<string, (uint Next, long Since)> doubts = [];
    long? retried;

    /// <summary>An answer that can't be right is waited out. When the server still gives it after a while, it was restored from a backup or closed the folder, and that is how it is now.</summary>
    public bool Lasting(string shelf, uint next = 0)
    {
        lock (gate)
        {
            if (doubts.TryGetValue(shelf, out var first) && first.Next <= next) return clock.GetElapsedTime(first.Since) > Patience;
            doubts[shelf] = (next, clock.GetTimestamp());
            return false;
        }
    }
    public void Settled(string shelf) { lock (gate) doubts.Remove(shelf); }

    /// <summary>Messages the server couldn't describe get another chance now and then, and with each start.</summary>
    public bool Retry() { lock (gate) { if (retried is { } last && clock.GetElapsedTime(last) < Pause) return false; retried = clock.GetTimestamp(); return true; } }
    public void Retried() { lock (gate) retried = clock.GetTimestamp(); }
    public Position? this[ulong message]
    {
        get { lock (gate) return known.TryGetValue(message, out var at) ? at : null; }
        set { lock (gate) if (value is { } at) known[message] = at; else known.Remove(message); }
    }
}

/// <summary>
/// One pass over the mailbox: what is new, what changed and what is gone since the cursor, then older mail that hasn't been fetched yet, the newest of the Inbox first.
/// A message counts as gone only when its folder answered in full without it and it turned up nowhere else. An error, an empty answer or a lost connection ends the pass instead.
/// </summary>
internal sealed class MailSync(Line line, Folders folders, Mapping mapping, Whereabouts where, Notes notes, bool gmail, TimeProvider clock, string? cursor)
{
    const int First = 50, Later = 200, Window = 500, MostUnreadable = 20;
    /// <summary>New mail doesn't wait until a large mailbox has been fetched.</summary>
    static readonly TimeSpan Turn = TimeSpan.FromSeconds(30);

    /// <param name="Next">Zero when the server doesn't say.</param>
    sealed record Look(uint Validity, uint Next, ulong Change, int Count, IReadOnlyList<uint> New, IReadOnlyList<uint>? Changed, HashSet<uint>? All, bool Restored = false);
    readonly record struct Step(IReadOnlyList<MessageHeader> Upserts, IReadOnlyList<string> Removed);

    readonly SyncState? earlier = SyncState.Read(cursor, gmail);
    readonly HashSet<string> closed = [];
    SyncState state = new(gmail);
    IReadOnlyList<Shelf> shelves = [];
    string? written = cursor;
    bool dirty;
    int unreadable, page = First;

    /// <summary>The folders that hold every message once.</summary>
    IEnumerable<Shelf> Sources => shelves.Where(s => s.Holds && !closed.Contains(s.Id) && (!gmail || s.Id is Folders.All or Folders.Trash or Folders.Junk)).OrderBy(s => s.Kind is FolderKind.Deleted or FolderKind.Junk ? 2 : s.Kind is FolderKind.Other ? 1 : 0);

    public async IAsyncEnumerable<SyncPage> RunAsync([EnumeratorCancellation] CancellationToken cancel)
    {
        bool reset = earlier == null;
        state = earlier ?? state;
        if (reset) state.Touched = notes.Touched(0).Now; else notes.Settle(state.Touched);
        dirty = reset;
        if (gmail) foreach (var (id, shelf) in state.Shelves) foreach (var (uid, known) in shelf.Items) where[known.Gmail] = new(id, shelf.Validity, uid);
        await foreach (var step in StepsAsync(cancel).ConfigureAwait(false)) { yield return Page(step, true, reset); reset = false; }
        yield return Page(new([], []), false, reset);
    }

    SyncPage Page(Step step, bool more, bool reset)
    {
        if (dirty || written == null) (written, dirty) = (state.Write(), false);
        int done = state.Shelves.Values.Sum(s => s.Items.Count);
        return new(step.Upserts, step.Removed, written, more, done, Math.Max(done, Sources.Sum(s => s.Count)), reset);
    }

    async IAsyncEnumerable<Step> StepsAsync([EnumeratorCancellation] CancellationToken cancel)
    {
        for (int stuck = 0, before = -1; ; )
        {
            shelves = await line.RunAsync(folders.ListAsync, cancel).ConfigureAwait(false);
            await foreach (var step in CatchUpAsync(false, cancel).ConfigureAwait(false)) yield return step;
            await foreach (var step in TouchedAsync(cancel).ConfigureAwait(false)) yield return step;
            if (state.Vague.Count > 0 && where.Retry()) await foreach (var step in RetryAsync(cancel).ConfigureAwait(false)) yield return step;
            await DropMissingAsync(cancel).ConfigureAwait(false);
            if (gmail) await foreach (var step in CompareTagsAsync(cancel).ConfigureAwait(false)) yield return step;
            if (gmail) await foreach (var step in CompareInboxAsync(cancel).ConfigureAwait(false)) yield return step;
            else if (before < 0) await foreach (var step in RotateAsync(cancel).ConfigureAwait(false)) yield return step;

            long began = clock.GetTimestamp();
            foreach (var s in Sources.ToArray())
            {
                if (state.Shelves.GetValueOrDefault(s.Id) is not { Complete: false } shelf) continue;
                await foreach (var step in OlderAsync(s, shelf, cancel).ConfigureAwait(false))
                {
                    yield return step;
                    if (clock.GetElapsedTime(began) > Turn) break;
                }
                if (clock.GetElapsedTime(began) > Turn) break;
            }
            if (Sources.All(s => state.Shelves.GetValueOrDefault(s.Id) is { Complete: true })) break;
            int now = state.Shelves.Values.Sum(s => s.Items.Count);
            if (now == before && ++stuck > 3) throw new MailException(MailError.Offline, "The mailbox changes faster than Correspo can read it. Correspo will try again.");
            before = now;
        }

        // A folder that can't be looked into may hold what left another one. While that is so, nothing counts as gone.
        if (state.Leaving.Count == 0 || closed.ToArray().Any(id => !where.Lasting(id))) yield break;
        // What left one folder may have reached another after that one was read.
        shelves = await line.RunAsync(folders.ListAsync, cancel).ConfigureAwait(false);
        await foreach (var step in CatchUpAsync(true, cancel).ConfigureAwait(false)) yield return step;
        var present = state.Shelves.SelectMany(s => s.Value.Items.Select(i => gmail ? Position.Gmail(i.Value.Gmail) : new Position(s.Key, s.Value.Validity, i.Key).Key)).ToHashSet();
        state.Leaving.RemoveWhere(present.Contains); dirty = true;
        foreach (var gone in state.Leaving.ToArray().Chunk(Window))
        {
            state.Leaving.ExceptWith(gone); dirty = true;
            foreach (string key in gone) if (Position.Number(key) is { } number) where[number] = null;
            yield return new([], gone);
        }
    }

    // What changed

    /// <param name="arrivals">Only look for messages that are new, and leave everything else for the next pass.</param>
    async IAsyncEnumerable<Step> CatchUpAsync(bool arrivals, [EnumeratorCancellation] CancellationToken cancel)
    {
        foreach (var s in Sources.ToArray())
        {
            var known = state.Shelves.GetValueOrDefault(s.Id);
            if (known != null && (arrivals ? s.Validity == known.Validity && s.Next == known.Next : known.Complete && Unchanged(s, known))) continue;
            Look look;
            try { look = await line.RunAsync((c, t) => LookAsync(c, s, known, arrivals, t), cancel).ConfigureAwait(false); }
            catch (ImapCommandException ex) when (s.Kind != FolderKind.Inbox && Failures.Command(ex).Error != MailError.Offline) { closed.Add(s.Id); continue; }
            catch (MailException ex) when (ex.Error == MailError.NotFound) { continue; }
            if (known == null || known.Validity != look.Validity || look.Restored)
            {
                if (arrivals) continue;
                // Under a new numbering every old number is void. The old items stay until the new ones are in.
                if (known != null) Leave(s, known, known.Items.Keys.ToArray());
                state.Shelves[s.Id] = new(look.Validity) { Next = look.Next, Change = look.Change, Complete = look.Count == 0 };
                dirty = true;
                continue;
            }
            if (look.All is { } all)
            {
                Leave(s, known, known.Items.Keys.Where(u => !all.Contains(u)).ToArray());
                if (all.Any(u => u < known.Next && !known.Items.ContainsKey(u))) (known.Complete, dirty) = (false, true);
            }
            if (look.New.Count > 0 || look.Next != known.Next)
            {
                // Many at once wait their turn behind the other folders. After a removal they can't, because they may be what was removed elsewhere.
                var newest = look.New.OrderDescending().Take(arrivals ? int.MaxValue : First).ToArray();
                if (newest.Length < look.New.Count) known.Complete = false;
                (known.Next, dirty) = (Math.Max(known.Next, Math.Max(look.Next, look.New.Count > 0 ? look.New.Max() + 1 : 0)), true);
                foreach (var part in newest.Chunk(Later)) yield return new(await FetchAsync(s, known, part, cancel).ConfigureAwait(false), []);
            }
            if (arrivals) continue;
            var changed = look.Changed;
            if (changed == null)
            {
                bool whole = look.Change > 0 || s.Unread != known.Items.Values.Count(k => (k.Marks & Known.Unread) != 0);
                changed = await CompareAsync(s, known, whole ? known.Items.Keys : s.Kind == FolderKind.Inbox ? known.Items.Keys.OrderDescending().Take(Window) : [], cancel).ConfigureAwait(false);
            }
            int brought = 0;
            foreach (var part in changed.OrderDescending().Chunk(Later)) { var news = await FetchAsync(s, known, part, cancel).ConfigureAwait(false); brought += news.Count; yield return new(news, []); }
            // What was announced but not delivered is asked for again next time.
            if (known.Change != look.Change && brought == changed.Count) (known.Change, dirty) = (look.Change, true);
        }
    }

    static bool Unchanged(Shelf s, Shelved known) => s.Validity == known.Validity && s.Next == known.Next && s.Count == known.Items.Count && s.Change == known.Change && (s.Change > 0 || s.Kind != FolderKind.Inbox && s.Unread == known.Items.Values.Count(k => (k.Marks & Known.Unread) != 0));

    async Task<Look> LookAsync(ImapClient client, Shelf s, Shelved? known, bool arrivals, CancellationToken cancel)
    {
        var folder = await Line.OpenAsync(client, s.Path, false, null, cancel, afresh: true).ConfigureAwait(false);
        var look = new Look(folder.UidValidity, folder.UidNext?.Id ?? 0, folder.HighestModSeq, folder.Count, [], [], null);
        if (look.Validity == 0) throw Doubtful();
        if (known == null || known.Validity != look.Validity) { where.Settled(s.Id); return look; }
        // Numbers only ever grow. A server that forgot some has lost its place, and nothing it says about missing mail can be believed.
        if (look.Next > 0 && look.Next < known.Next) return where.Lasting(s.Id, look.Next) ? look with { Restored = true } : throw Doubtful();
        where.Settled(s.Id);
        uint from = Math.Max(1, known.Next);
        if (look.Next != known.Next) look = look with { New = [.. (await folder.SearchAsync(SearchQuery.Uids(new UniqueIdRange(new UniqueId(from), UniqueId.MaxValue)), cancel).ConfigureAwait(false)).Select(u => u.Id).Where(u => u >= from && !known.Items.ContainsKey(u))] };
        if (arrivals) return look;
        if (known.Complete && known.Items.Count + look.New.Count != folder.Count) look = look with { All = await AllAsync(folder, cancel).ConfigureAwait(false) };
        if (look.Change == 0 || known.Change == 0 || look.Change < known.Change) return look with { Changed = null };
        if (look.Change == known.Change || known.Items.Count == 0) return look;
        var request = mapping.Light(); request.ChangedSince = known.Change;
        var news = await folder.FetchAsync(new UniqueIdRange(UniqueId.MinValue, new UniqueId(Math.Max(1, known.Next - 1))), request, cancel).ConfigureAwait(false);
        return look with { Changed = [.. news.Where(m => known.Items.TryGetValue(m.UniqueId.Id, out var old) && old != mapping.Seen(m)).Select(m => m.UniqueId.Id)] };
    }

    static MailException Doubtful() => new(MailError.Offline, "The mail service gave an answer that can't be right, so nothing was changed. Correspo will try again.");

    /// <summary>Every number in the folder, or null when the list and the count of the server don't agree, as while another program is deleting.</summary>
    static async Task<HashSet<uint>?> AllAsync(ImapFolder folder, CancellationToken cancel)
    {
        var all = (await folder.SearchAsync(SearchQuery.All, cancel).ConfigureAwait(false)).Select(u => u.Id).ToHashSet();
        return all.Count == folder.Count ? all : null;
    }

    void Leave(Shelf s, Shelved known, uint[] uids)
    {
        foreach (uint uid in uids)
        {
            state.Leaving.Add(gmail ? Position.Gmail(known.Items[uid].Gmail) : new Position(s.Id, known.Validity, uid).Key);
            known.Items.Remove(uid);
        }
        dirty |= uids.Length > 0;
    }

    /// <summary>A folder that is missing from the list is asked for by name before its messages count as gone.</summary>
    async Task DropMissingAsync(CancellationToken cancel)
    {
        foreach (string id in state.Shelves.Keys.Where(id => !shelves.Any(s => s.Id == id && s.Holds)).ToArray())
        {
            if (gmail || await line.RunAsync((c, t) => folders.ExistsAsync(c, id, t), cancel).ConfigureAwait(false)) continue;
            Leave(new(id, id, "", null, FolderKind.Other, false), state.Shelves[id], [.. state.Shelves[id].Items.Keys]);
            state.Shelves.Remove(id); dirty = true;
        }
    }

    /// <summary>Asks for the flags alone, and returns the messages where they aren't what they were.</summary>
    async Task<IReadOnlyList<uint>> CompareAsync(Shelf s, Shelved known, IEnumerable<uint> uids, CancellationToken cancel)
    {
        List<uint> changed = [];
        foreach (var part in uids.OrderDescending().Chunk(Window).ToArray())
            changed.AddRange((await AskAsync(s, known.Validity, part, mapping.Light(), cancel).ConfigureAwait(false)).Where(m => known.Items.TryGetValue(m.UniqueId.Id, out var old) && old != mapping.Seen(m)).Select(m => m.UniqueId.Id));
        return changed;
    }

    /// <summary>Some servers can't say which flags changed. Each pass then compares one more window of the mailbox, so every message has its turn.</summary>
    async IAsyncEnumerable<Step> RotateAsync([EnumeratorCancellation] CancellationToken cancel)
    {
        var windows = Sources.Where(s => s.Change == 0 && state.Shelves.ContainsKey(s.Id)).SelectMany(s => state.Shelves[s.Id].Items.Keys.OrderDescending().Chunk(Window).Skip(s.Kind == FolderKind.Inbox ? 1 : 0).Select(w => (Shelf: s, Uids: w))).ToArray();
        if (windows.Length == 0) yield break;
        var (shelf, uids) = windows[state.Turn % windows.Length];
        (state.Turn, dirty) = ((state.Turn + 1) % windows.Length, true);
        var known = state.Shelves[shelf.Id];
        var changed = await CompareAsync(shelf, known, uids, cancel).ConfigureAwait(false);
        if (changed.Count > 0) yield return new(await FetchAsync(shelf, known, changed, cancel).ConfigureAwait(false), []);
    }

    /// <summary>Brings the messages again that look different because of a note made here.</summary>
    async IAsyncEnumerable<Step> TouchedAsync([EnumeratorCancellation] CancellationToken cancel)
    {
        var (messages, now) = notes.Touched(state.Touched);
        if (now == state.Touched) yield break;
        var numbers = messages.Select(Position.Number).OfType<ulong>().ToHashSet();
        var places = messages.Select(Position.Parse).OfType<Position>().ToLookup(p => p.Shelf);
        foreach (var s in Sources.ToArray())
        {
            if (state.Shelves.GetValueOrDefault(s.Id) is not { } known) continue;
            uint[] uids = gmail ? [.. known.Items.Where(i => numbers.Contains(i.Value.Gmail)).Select(i => i.Key)] : [.. places[s.Id].Where(p => p.Validity == known.Validity && known.Items.ContainsKey(p.Uid)).Select(p => p.Uid)];
            foreach (var part in uids.Chunk(Later)) yield return new(await FetchAsync(s, known, part, cancel).ConfigureAwait(false), []);
        }
        (state.Touched, dirty) = (now, true);
    }

    async IAsyncEnumerable<Step> RetryAsync([EnumeratorCancellation] CancellationToken cancel)
    {
        foreach (string key in state.Vague.ToArray())
        {
            if (Position.Parse(key) is not { } at || Sources.FirstOrDefault(s => s.Id == at.Shelf) is not { } s || state.Shelves.GetValueOrDefault(s.Id) is not { } known || known.Validity != at.Validity || !known.Items.ContainsKey(at.Uid)) { state.Vague.Remove(key); dirty = true; continue; }
            var again = await FetchAsync(s, known, [at.Uid], cancel).ConfigureAwait(false);
            if (!state.Vague.Contains(key)) yield return new(again, []);
        }
    }

    /// <summary>A label that was renamed or deleted elsewhere changes all of its messages, and nothing promises that Gmail counts that as a change of each. So their labels are compared once.</summary>
    async IAsyncEnumerable<Step> CompareTagsAsync([EnumeratorCancellation] CancellationToken cancel)
    {
        var now = shelves.Where(s => s.Kind == FolderKind.Other).Select(s => s.Path).ToHashSet(StringComparer.Ordinal);
        if (now.SetEquals(state.Tags)) yield break;
        if (!state.Tags.IsSubsetOf(now) && shelves.FirstOrDefault(s => s.Id == Folders.All) is { } all && state.Shelves.GetValueOrDefault(all.Id) is { } known)
        {
            var changed = await CompareAsync(all, known, known.Items.Keys, cancel).ConfigureAwait(false);
            foreach (var part in changed.OrderDescending().Chunk(Later)) yield return new(await FetchAsync(all, known, part, cancel).ConfigureAwait(false), []);
        }
        state.Tags.Clear(); state.Tags.UnionWith(now); dirty = true;
    }

    /// <summary>Gmail should report a changed label like a changed flag. If the Inbox still counts differently, its list decides.</summary>
    async IAsyncEnumerable<Step> CompareInboxAsync([EnumeratorCancellation] CancellationToken cancel)
    {
        if (shelves.FirstOrDefault(s => s.Id == Folders.All) is not { } all || shelves.FirstOrDefault(s => s.Id == Folders.Inbox) is not { } inbox || state.Shelves.GetValueOrDefault(all.Id) is not { Complete: true } known) yield break;
        if (inbox.Count == known.Items.Values.Count(k => (k.Marks & Known.Inbox) != 0)) yield break;
        var listed = await line.RunAsync((c, t) => InboxAsync(c, all, known.Validity, t), cancel).ConfigureAwait(false);
        var wrong = known.Items.Where(k => (k.Value.Marks & Known.Inbox) != 0 != listed.Contains(k.Key)).Select(k => k.Key).OrderDescending().ToArray();
        foreach (var part in wrong.Chunk(Later)) yield return new(await FetchAsync(all, known, part, cancel).ConfigureAwait(false), []);
    }
    static async Task<HashSet<uint>> InboxAsync(ImapClient client, Shelf all, uint validity, CancellationToken cancel)
    {
        var folder = await Line.OpenAsync(client, all.Path, false, validity, cancel).ConfigureAwait(false);
        return [.. (await folder.SearchAsync(SearchQuery.GMailRawSearch("in:inbox"), cancel).ConfigureAwait(false)).Select(u => u.Id)];
    }

    // Older mail

    async IAsyncEnumerable<Step> OlderAsync(Shelf s, Shelved known, [EnumeratorCancellation] CancellationToken cancel)
    {
        HashSet<uint>? all; HashSet<uint> first = [];
        try
        {
            all = await line.RunAsync(async (c, t) => await AllAsync(await Line.OpenAsync(c, s.Path, false, known.Validity, t, afresh: true).ConfigureAwait(false), t).ConfigureAwait(false), cancel).ConfigureAwait(false);
            if (gmail && s.Id == Folders.All) first = await line.RunAsync((c, t) => InboxAsync(c, s, known.Validity, t), cancel).ConfigureAwait(false);
        }
        catch (MailException ex) when (ex.Error == MailError.NotFound) { yield break; }
        if (all == null) yield break;
        Leave(s, known, [.. known.Items.Keys.Where(u => !all.Contains(u))]);
        if (all.Count > 0) known.Next = Math.Max(known.Next, all.Max() + 1);
        var missing = new Queue<uint>(all.Where(u => !known.Items.ContainsKey(u)).OrderByDescending(first.Contains).ThenByDescending(u => u));
        while (missing.Count > 0)
        {
            List<uint> part = [];
            while (part.Count < page && missing.TryDequeue(out uint uid)) part.Add(uid);
            var found = await FetchAsync(s, known, part, cancel).ConfigureAwait(false);
            page = Later;
            if (missing.Count == 0) (known.Complete, dirty) = (true, true);
            yield return new(found, []);
        }
        if (!known.Complete) (known.Complete, dirty) = (true, true);
    }

    Task<IReadOnlyList<IMessageSummary>> AskAsync(Shelf s, uint validity, IReadOnlyCollection<uint> uids, FetchRequest request, CancellationToken cancel) => line.RunAsync(async (c, t) =>
    {
        var folder = await Line.OpenAsync(c, s.Path, false, validity, t).ConfigureAwait(false);
        try { return await Line.FetchAsync(folder, uids, request, t).ConfigureAwait(false); }
        catch (ImapCommandException ex) when (Failures.Command(ex).Error == MailError.Offline) { throw Failures.Command(ex); }
    }, cancel);

    /// <summary>Complete headers for these messages. One the server can't describe is found by halving, and shown as unreadable instead of holding up the rest.</summary>
    async Task<IReadOnlyList<MessageHeader>> FetchAsync(Shelf s, Shelved known, IReadOnlyCollection<uint> uids, CancellationToken cancel)
    {
        List<MessageHeader> headers = [];
        try
        {
            // One that is left out of an answer is asked for once more. If it is there after all, but only without a description, it is shown like that.
            var left = uids;
            for (int i = 0; i < 2 && left.Count > 0; i++)
            {
                var found = await AskAsync(s, known.Validity, left, mapping.Full(true), cancel).ConfigureAwait(false);
                Take(found, false);
                left = [.. left.Except(found.Select(m => m.UniqueId.Id))];
            }
            if (left.Count > 0) Take(await AskAsync(s, known.Validity, left, mapping.Bare(), cancel).ConfigureAwait(false), true);
        }
        catch (Exception ex) when (Refused(ex) && uids.Count > 1)
        {
            headers.Clear();
            foreach (var half in uids.Chunk((uids.Count + 1) / 2)) headers.AddRange(await FetchAsync(s, known, half, cancel).ConfigureAwait(false));
        }
        catch (Exception ex) when (Refused(ex))
        {
            try { Take(await AskAsync(s, known.Validity, uids, mapping.Full(false), cancel).ConfigureAwait(false), false); }
            catch (Exception again) when (Refused(again))
            {
                if (++unreadable > MostUnreadable) throw Unwilling();
                try { Take(await AskAsync(s, known.Validity, uids, mapping.Bare(), cancel).ConfigureAwait(false), true); }
                catch (Exception last) when (Refused(last)) { throw Unwilling(); }
            }
        }
        return headers;

        void Take(IEnumerable<IMessageSummary> found, bool vague)
        {
            foreach (var m in found.OrderByDescending(m => m.UniqueId.Id))
            {
                var seen = mapping.Seen(m);
                var at = new Position(s.Id, known.Validity, m.UniqueId.Id);
                // What is known in full isn't replaced by less.
                if (gmail && seen.Gmail == 0 || vague && known.Items.ContainsKey(at.Uid) && !state.Vague.Contains(at.Key)) continue;
                known.Items[at.Uid] = seen; dirty = true;
                if (gmail) where[seen.Gmail] = at;
                if (vague) { state.Vague.Add(at.Key); where.Retried(); } else state.Vague.Remove(at.Key);
                headers.Add(mapping.Header(m, s, gmail ? Position.Gmail(seen.Gmail) : at.Key));
            }
        }
    }
    static MailException Unwilling() => new(MailError.Offline, "The mail service doesn't hand over its messages right now. Correspo will try again.");
    static bool Refused(Exception ex) => ex is UnreadableException or ImapCommandException;
}
