namespace Correspo.Shell;

/// <summary>
/// Keeps the choice about suggested words, and forgetting them, the same in every mailbox on this PC. The one that is open does it itself. The others only have a folder, and what is sent there in the meantime mustn't be learned later either.
/// </summary>
static class SuggestedWords
{
    public static string FolderIn(string root) => Path.Combine(root, "typing");
    static List<string> Closed(Desk desk) => [.. ((string[])[Workspace.Practice, Workspace.Outlook]).Select(k => Path.Combine(desk.Profile, k)).Append(desk.Accounts.Shared).Concat(desk.Accounts.All.Select(a => desk.Accounts.FolderOf(a.Id)).Where(f => Directory.Exists(Path.Combine(f, "index"))))
        .Where(root => root != desk.Work?.Root && Directory.Exists(root)).Select(FolderIn)];

    /// <summary>For the mailbox that has just been opened.</summary>
    public static Task OpenedAsync(Desk desk) { var (work, on) = (desk.Work, desk.Pref.SuggestWords); return TryAsync(desk, () => work.Phrases.UseAsync(on)); }
    public static Task ChangedAsync(Desk desk)
    {
        var (work, on, closed) = (desk.Work, desk.Pref.SuggestWords, Closed(desk));
        return TryAsync(desk, async () => { if (work != null) await work.Phrases.UseAsync(on); if (!on) foreach (var folder in closed) await PhraseBook.RestAsync(folder, desk.Clock.GetUtcNow()); });
    }
    public static Task<bool> ForgetAsync(Desk desk)
    {
        var (work, on, closed) = (desk.Work, desk.Pref.SuggestWords, Closed(desk));
        return TryAsync(desk, async () =>
        {
            if (work != null) await work.Phrases.ForgetAsync();
            foreach (var folder in closed) { await PhraseBook.ForgetAsync(folder, desk.Clock.GetUtcNow()); if (!on) await PhraseBook.RestAsync(folder, desk.Clock.GetUtcNow()); }
        });
    }
    /// <summary>Mail works without this, so a file that can't be opened is noted and nothing else happens.</summary>
    static async Task<bool> TryAsync(Desk desk, Func<Task> work)
    {
        try { await Task.Run(work); return true; }
        catch (Exception ex) { desk.Record(ex); return false; }
    }
}
