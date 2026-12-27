namespace Correspo.Shell;

/// <summary>
/// The search of the list on screen. It narrows the place the user is in and is not a place of its own: nothing goes into Back and Forward,
/// the open email and a draft stay as they are, and when the search ends the list is as it was.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Ctrl+E searches all mail, and with Shift the list on screen.</summary>
    internal const string ListSearchKeys = "Ctrl+Shift+E";
    readonly ListSearch listSearch = new("Search", ListSearchKeys);
    readonly DispatcherTimer narrowing = new() { Interval = TimeSpan.FromMilliseconds(130) };
    /// <summary>What the list is searched for, and what the rows on screen were searched for. They differ while a search is on its way.</summary>
    string narrow = "", shownNarrow = "";
    /// <summary>The list the search belongs to, and the mailbox that list is in.</summary>
    ListScope? narrowed; Workspace? narrowedIn; string? narrowedOf;
    /// <summary>The list as it was when the search began: the open email, everything selected, and where it was scrolled to.</summary>
    (MessageKey? Selected, MessageKey[] All, double Offset, BoxFilter Filter)? unsearched;
    /// <summary>Headers of the whole list while only its matches are shown.</summary>
    MessageHeader[]? basis;
#if CHECKS
    internal ListSearch ListSearch => listSearch;
    internal string Narrow => shownNarrow;
#endif

    FrameworkElement BuildListSearch()
    {
        listSearch.Box.Id("List.Search"); listSearch.Frame.Margin = new(0, Space.X3, 0, 0);
        listSearch.Typed += () =>
        {
            narrowing.Stop();
            string text = listSearch.Applied; if (text == narrow) return;
            // The whole list comes back at once. Matches wait for a pause in the typing.
            if (text.Length == 0) _ = NarrowAsync(); else narrowing.Start();
        };
        narrowing.Tick += (_, _) => _ = NarrowAsync();
        listSearch.Entered += () => _ = Dispatcher.InvokeAsync(async () =>
        {
            await NarrowAsync(); if (rows.Count == 0) return;
            // With a draft open, Enter stays a way to see the matches and not a way to leave the draft.
            if (list.SelectedItem == null) { if (active != null) { list.Focus(); return; } list.SelectedIndex = 0; }
            list.FocusRow(list.SelectedItem!);
        });
        listSearch.Left += () => { if (list.SelectedItem != null) list.FocusRow(list.SelectedItem); else list.Focus(); };
        listSearch.Basis = () => shownNarrow.Length == 0 ? basis ??= [.. rows.Select(r => r.Header)] : basis ?? [];
        listSearch.Me = () => Desk.Connected ? ((place.Scope.Account ?? place.Account) is { } id ? Desk.Work.AccountOf(id) : Desk.Work.Primary)?.Address.Address : null;
        listSearch.Mailbox = () => Desk.Connected && ((place.Scope.Account ?? place.Account) is { } id ? Desk.Work.AccountOf(id) : Desk.Work.Primary) is { } account ? (Desk.Work, account.Id) : null;
        return listSearch.Frame;
    }
    internal void FocusListSearch() { ShowCalendar(false); listSearch.Focus(); }
    static ListScope Narrowed(Place at, string within) => In(within.Length > 0 ? ListScope.Search(within, at.Scope) : at.Scope, at.Account);
    /// <summary>True for a search that asks for unread mail, as the Unread filter does. An exclusion, -is:unread, asks for the opposite.</summary>
    static bool AsksUnread(string search) => unreadTerm.IsMatch(search);
    static readonly System.Text.RegularExpressions.Regex unreadTerm = new("""(?<![\w"-])(?:is:unread|(?:is)?read:(?:no|false))(?![\w"])""", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    /// <summary>Another list is shown, so the search of the last one is over.</summary>
    void Unnarrow() { narrowing.Stop(); narrow = ""; narrowed = null; narrowedOf = null; unsearched = null; listSearch.Set(""); }

    /// <summary>Shows the matches of what is in the field, or the whole list again when the field is empty.</summary>
    internal async Task NarrowAsync()
    {
        narrowing.Stop();
        string text = listSearch.Applied; if (text == narrow || !Desk.Connected) return;
        if (narrow.Length == 0) unsearched = (place.Selected, [.. list.SelectedItems.Cast<MessageItem>().Select(i => i.Key)], listed == load ? list.Offset : place.ListOffset, place.Filter);
        narrow = text;
        if (text.Length > 0) { await LoadAsync(false, typed: true, same: true); return; }
        var was = unsearched; unsearched = null;
        // An email chosen among the matches stays the open one, and the whole list is shown around it.
        bool chose = place.Selected != null && place.Selected != was?.Selected;
        if (was is not { } then || chose || then.Filter != place.Filter) { await LoadAsync(false, typed: true, still: true, same: true); return; }
        place = place with { Selected = then.Selected, ListOffset = then.Offset, ReaderOffset = 0 };
        int mine = load + 1; await LoadAsync(true, exact: true, typed: true, still: true, same: true);
        if (mine != load || then.All.Length < 2) return;
        var all = then.All.ToHashSet(); var again = rows.Where(r => all.Contains(r.Key)).ToList(); if (again.Count < 2) return;
        choosing = true; list.SelectMany(again); choosing = false;
        if (active == null) ShowSummary();
        ShowCommands(); Summarise();
    }
}
