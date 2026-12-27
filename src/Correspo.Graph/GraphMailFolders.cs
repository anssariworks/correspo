using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>The folder tree. It is listed whole or not at all, because a gap in it would look like a folder that somebody deleted.</summary>
internal sealed class GraphMailFolders(GraphClient client, Account owner, TimeProvider clock)
{
    const string Fields = "$select=id,displayName,parentFolderId,childFolderCount,totalItemCount,unreadItemCount&$top=100";
    static readonly TimeSpan Fresh = TimeSpan.FromSeconds(10);
    static readonly (string Name, FolderKind Kind)[] standard = [("inbox", FolderKind.Inbox), ("drafts", FolderKind.Drafts), ("sentitems", FolderKind.Sent), ("archive", FolderKind.Archive),
        ("deleteditems", FolderKind.Deleted), ("junkemail", FolderKind.Junk), ("outbox", FolderKind.Outbox)];

    volatile Dictionary<string, FolderKind>? kinds;
    volatile IReadOnlyList<MailFolder>? last;
    Tuple<IReadOnlyList<MailFolder>, long>? unused;

    /// <summary>For the store, which lists the folders right before it asks for a sync. That list then serves once more.</summary>
    public async Task<IReadOnlyList<MailFolder>> ShownAsync(CancellationToken cancel)
    {
        var folders = await ListAsync(cancel).ConfigureAwait(false);
        unused = new(folders, clock.GetTimestamp());
        return folders;
    }
    public Task<IReadOnlyList<MailFolder>> RecentAsync(CancellationToken cancel) =>
        Interlocked.Exchange(ref unused, null) is { } kept && clock.GetElapsedTime(kept.Item2) < Fresh ? Task.FromResult(kept.Item1) : ListAsync(cancel);

    public async Task<IReadOnlyList<MailFolder>> ListAsync(CancellationToken cancel)
    {
        var kind = await KindsAsync(cancel).ConfigureAwait(false);
        List<JsonElement> found = [], level = await AllAsync(await client.GetAsync("me/mailFolders?" + Fields, cancel).ConfigureAwait(false), cancel).ConfigureAwait(false);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (level.Count > 0)
        {
            level.RemoveAll(f => Text(f, "id").Length == 0 || !seen.Add(Text(f, "id")));
            found.AddRange(level);
            var parents = level.Where(f => Number(f, "childFolderCount") > 0).ToArray();
            level = [];
            foreach (var reply in await client.BatchAsync([.. parents.Select(p => Call.Get($"me/mailFolders/{Id(Text(p, "id"))}/childFolders?{Fields}"))], cancel).ConfigureAwait(false))
                // A folder that was deleted a moment ago has no children. Any other trouble stops the listing.
                if (!reply.Missing) level.AddRange(await AllAsync(reply.Need(), cancel).ConfigureAwait(false));
        }
        // Search folders repeat messages that live somewhere else.
        found.RemoveAll(f => Text(f, "@odata.type").Contains("mailSearchFolder", StringComparison.OrdinalIgnoreCase));
        if (!found.Any(f => kind.GetValueOrDefault(Text(f, "id")) == FolderKind.Inbox)) throw new GraphException(MailError.Timeout, "Microsoft 365 didn't list the folders of this mailbox. Correspo will try again.");
        var listed = found.Select(f => Text(f, "id")).ToHashSet(StringComparer.Ordinal);
        var order = standard.Select(s => s.Kind).ToList();
        IReadOnlyList<MailFolder> folders = [.. found.Select(f => Folder(f, kind, listed)).OrderBy(f => order.IndexOf(f.Kind) is >= 0 and var i ? i : order.Count)];
        return last = folders;
    }

    MailFolder Folder(JsonElement f, Dictionary<string, FolderKind> kind, HashSet<string>? listed) => new(owner.Id, Text(f, "id"), Text(f, "parentFolderId") is { Length: > 0 } parent && listed?.Contains(parent) != false ? parent : null,
        Text(f, "displayName"), kind.GetValueOrDefault(Text(f, "id")), Number(f, "totalItemCount"), Number(f, "unreadItemCount"));

    async Task<List<JsonElement>> AllAsync(JsonElement page, CancellationToken cancel)
    {
        List<JsonElement> all = [];
        while (true)
        {
            if (Part(page, "value") is not { ValueKind: JsonValueKind.Array } value) throw GraphClient.Unreadable();
            all.AddRange(value.EnumerateArray());
            if (Known(page, "@odata.nextLink") is not { } next) return all;
            page = await client.GetAsync(next, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Folder names follow the owner's language, so the ones every mailbox has are asked for by their fixed names. Their ids never change.</summary>
    async Task<Dictionary<string, FolderKind>> KindsAsync(CancellationToken cancel)
    {
        if (kinds is { } known && known.Count == standard.Length) return known;
        var replies = await client.BatchAsync([.. standard.Select(s => Call.Get($"me/mailFolders/{s.Name}?$select=id"))], cancel).ConfigureAwait(false);
        var found = new Dictionary<string, FolderKind>(StringComparer.Ordinal);
        for (int i = 0; i < replies.Length; i++)
            // Not every mailbox has an archive.
            if (!replies[i].Missing && Text(replies[i].Need(), "id") is { Length: > 0 } id) found[id] = standard[i].Kind;
        return kinds = found;
    }

    /// <summary>What a folder is for, or null when the tree doesn't have it.</summary>
    public async Task<FolderKind?> KindAsync(string id, CancellationToken cancel) =>
        (last?.FirstOrDefault(f => f.Id == id) ?? (await ListAsync(cancel).ConfigureAwait(false)).FirstOrDefault(f => f.Id == id))?.Kind;
    public async Task<string?> StandardAsync(FolderKind kind, CancellationToken cancel) => (await KindsAsync(cancel).ConfigureAwait(false)).FirstOrDefault(k => k.Value == kind).Key;

    /// <summary>
    /// Deletes messages for good. The service doesn't say where a deleted message goes, and one that only landed in Deleted Items would still be there for everybody to see. So that is looked up, and
    /// such a message is deleted once more.
    /// </summary>
    public async Task<Reply[]> EraseAsync(IReadOnlyList<string> ids, CancellationToken cancel)
    {
        if (ids.Count == 0) return [];
        var bin = await StandardAsync(FolderKind.Deleted, cancel).ConfigureAwait(false);
        Call[] Deletion(IEnumerable<int> which) => [.. which.Select(i => new Call(HttpMethod.Delete, "me/messages/" + Id(ids[i])))];
        var replies = await client.BatchAsync(Deletion(Enumerable.Range(0, ids.Count)), cancel).ConfigureAwait(false);
        int[] done = [.. Enumerable.Range(0, ids.Count).Where(i => replies[i].Problem == null || replies[i] is { Missing: true, Doubt: true })];
        var places = await client.BatchAsync([.. done.Select(i => Call.Get($"me/messages/{Id(ids[i])}?$select=id,parentFolderId"))], cancel).ConfigureAwait(false);
        int[] still = [.. done.Where((_, n) => places[n].Problem == null && Text(places[n].Body, "parentFolderId") == bin)];
        // Without an answer to that question it isn't certain that anything is gone.
        foreach (var (i, place) in done.Zip(places)) replies[i] = place.Problem == null || place.Missing ? new(204, default, null) : place;
        foreach (var (i, reply) in still.Zip(await client.BatchAsync(Deletion(still), cancel).ConfigureAwait(false))) if (reply is not { Missing: true, Doubt: true }) replies[i] = reply;
        return replies;
    }

    // The user's own folders

    public async Task<MailFolder> CreateAsync(string? parent, string name, CancellationToken cancel)
    {
        name = Clean(name);
        var path = parent == null ? "me/mailFolders" : $"me/mailFolders/{Id(parent)}/childFolders";
        try { return Folder(await client.PostAsync(path, new JsonObject { ["displayName"] = name }, cancel).ConfigureAwait(false), [], null) with { ParentId = parent }; }
        catch (GraphException ex) when (ex.Error == MailError.Conflict) { throw Taken(ex); }
        catch (GraphException ex) when (ex.Error == MailError.NotFound && parent != null) { throw new MailException(MailError.NotFound, "The parent folder no longer exists.", ex); }
        catch (GraphException ex) when (ex.Lost)
        {
            // Had there been one of this name before, the answer would have been a refusal. So one that is there now is the new one.
            if ((await ListAsync(cancel).ConfigureAwait(false)).FirstOrDefault(f => f.ParentId == parent && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } made) return made;
            throw;
        }
    }

    public async Task<MailFolder> RenameAsync(string id, string name, CancellationToken cancel)
    {
        name = Clean(name);
        var (folder, _) = await OwnAsync(id, cancel).ConfigureAwait(false);
        try { await GraphMailBatch.TwiceAsync(() => client.PatchAsync("me/mailFolders/" + Id(id), new JsonObject { ["displayName"] = name }, cancel)).ConfigureAwait(false); }
        catch (GraphException ex) when (ex.Error == MailError.Conflict) { throw Taken(ex); }
        return folder with { Name = name };
    }

    /// <summary>Microsoft would throw the messages away together with their folder, so they are moved out first, and the folder goes only when it is empty.</summary>
    public async Task DeleteAsync(string id, CancellationToken cancel)
    {
        var (folder, all) = await OwnAsync(id, cancel).ConfigureAwait(false);
        List<MailFolder> doomed = [folder];
        for (int i = 0; i < doomed.Count; i++) doomed.AddRange(all.Where(f => f.ParentId == doomed[i].Id));
        if (doomed.Any(f => f.Kind != FolderKind.Other)) throw Standard();
        var bin = await StandardAsync(FolderKind.Deleted, cancel).ConfigureAwait(false) ?? throw GraphClient.Unreadable();
        await RestRulesAsync(doomed.Select(f => f.Id).ToHashSet(StringComparer.Ordinal), cancel).ConfigureAwait(false);
        foreach (var one in Enumerable.Reverse(doomed)) await EmptyAsync(one.Id, bin, cancel).ConfigureAwait(false);
        try { await GraphMailBatch.TwiceAsync(() => client.JsonAsync(HttpMethod.Delete, "me/mailFolders/" + Id(id), null, cancel)).ConfigureAwait(false); }
        catch (GraphException ex) when (ex.Error == MailError.NotFound) { } // gone, which is what was asked for
        (last, unused) = (null, null);
    }

    async Task EmptyAsync(string folder, string bin, CancellationToken cancel)
    {
        for (int stuck = 0; ;)
        {
            JsonElement page;
            try { page = await client.GetAsync($"me/mailFolders/{Id(folder)}/messages?$select=id&$top=100", cancel, GraphClient.LastingIds).ConfigureAwait(false); }
            catch (GraphException ex) when (ex.Error == MailError.NotFound) { return; }
            if (Part(page, "value") is not { ValueKind: JsonValueKind.Array } value) throw GraphClient.Unreadable();
            if (value.GetArrayLength() == 0) return;
            var replies = await client.BatchAsync([.. value.EnumerateArray().Select(m => new Call(HttpMethod.Post, $"me/messages/{Id(Text(m, "id"))}/move", new JsonObject { ["destinationId"] = bin }))], cancel).ConfigureAwait(false);
            // Someone else may be taking messages out at the same time. When none of a page moved, trying for ever wouldn't help.
            if (replies.All(r => r.Problem != null) && ++stuck == 3) replies[0].Need();
        }
    }

    /// <summary>A rule that files mail into a folder that is about to go is switched off. Without the right to change rules this is left to Exchange, which stops a rule that fails.</summary>
    async Task RestRulesAsync(HashSet<string> doomed, CancellationToken cancel)
    {
        try
        {
            foreach (var rule in List(await client.GetAsync("me/mailFolders/inbox/messageRules", cancel).ConfigureAwait(false), "value").Where(r => Yes(r, "isEnabled") && !Yes(r, "isReadOnly") && Part(r, "actions") is { } then
                && (doomed.Contains(Text(then, "moveToFolder")) || doomed.Contains(Text(then, "copyToFolder")))))
                await GraphMailBatch.TwiceAsync(() => client.PatchAsync("me/mailFolders/inbox/messageRules/" + Id(Text(rule, "id")), new JsonObject { ["isEnabled"] = false }, cancel)).ConfigureAwait(false);
        }
        catch (GraphException ex) when (ex.Error == MailError.AccessDenied) { }
    }

    async Task<(MailFolder Folder, IReadOnlyList<MailFolder> All)> OwnAsync(string id, CancellationToken cancel)
    {
        var all = await ListAsync(cancel).ConfigureAwait(false);
        var folder = all.FirstOrDefault(f => f.Id == id) ?? throw new MailException(MailError.NotFound, "That folder no longer exists.");
        return folder.Kind == FolderKind.Other ? (folder, all) : throw Standard();
    }

    static MailException Standard() => new(MailError.Invalid, "Folders that belong to the mailbox itself can't be renamed or deleted.");
    static MailException Taken(GraphException ex) => new(MailError.Conflict, "There's already a folder with that name here.", ex);
    static string Clean(string name) => name.Trim() is { Length: > 0 and <= 255 } clean && !clean.Any(char.IsControl) ? clean : throw new MailException(MailError.Invalid, "Give the folder a name of up to 255 characters.");
}
