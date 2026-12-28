namespace Correspo.Shell;

/// <summary>
/// Emails open in tabs of their own, beside the drafts. The list and the email chosen in it stay as they are, and the Mail tab leads back to them.
/// All of these tabs share one reader, made when the first is opened and gone with the last, so ten tabs cost no more memory than one.
/// </summary>
public sealed partial class MainWindow
{
    internal sealed class MailTab(MessageRow row, Button tab)
    {
        public MessageRow Row = row; public Button Tab => tab;
        /// <summary>Where its text was scrolled to when another tab was brought up.</summary>
        public double Offset; public bool Seen;
        /// <summary>What the list was searched for when the tab was opened.</summary>
        public IReadOnlyList<string> Words = [];
    }
    readonly List<MailTab> mails = [];
    MailTab? aside; ReaderView? second; int turning;
    /// <summary>A draft or an email in a tab of its own covers the email the list points at.</summary>
    bool Covered => active != null || aside != null || news != null;
    /// <summary>The reader on screen.</summary>
    ReaderView Front => aside != null && second != null ? second : reader;
    internal IReadOnlyList<MailTab> Mails => mails;
    internal MailTab? Aside => aside;
    internal ReaderView? TabReader => second;
    internal bool InTab(IReadOnlyList<MessageRow> rows) => rows.Count == 1 && aside?.Row.Key == rows[0].Key;

    internal void OpenTab(MessageRow row) => _ = OpenTabAsync(row);
    internal async Task OpenTabAsync(MessageRow row)
    {
        if (mails.FirstOrDefault(m => m.Row.Key == row.Key) is not { } tab)
        {
            MailTab made = null!; var b = TabButton(NameOf(row), Icons.Mail, () => _ = ShowTabAsync(made)).Id("Tab.Message"); tab = made = new(row, b) { Words = Searched() };
            var close = TabClose("Close this tab", () => CloseTab(made)); close.Click += (_, e) => e.Handled = true; ((StackPanel)b.Content).Children.Add(close);
            b.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; CloseTab(made); } };
            rests.On(b, () => _ = ShowTabAsync(made)); mails.Add(tab); tabs.Children.Add(b); Mark();
        }
        await ShowTabAsync(tab);
    }
    static string NameOf(MessageRow row) => SubjectText.Display(row.Header.Subject) is { Length: > 0 } s ? s : "(No subject)";
    internal async Task ShowTabAsync(MailTab tab)
    {
        ShowCalendar(false); if (aside == tab || !mails.Contains(tab)) return;
        int mine = ++turning; opening.Stop();
        await KeepOffsetAsync(); if (mine != turning || !mails.Contains(tab)) return;
        if (active != null) { _ = active.View?.SaveAsync(); active = null; }
        LeaveMessage(null); DropNews(); foreach (var d in drafts) d.View?.Show(false);
        aside = tab; var view = second ??= Second();
        reader.Visibility = Visibility.Collapsed; summaryPane.Visibility = Visibility.Collapsed; HideWaiting(); view.Visibility = Visibility.Visible;
        Mark(); tab.Tab.BringIntoView(); ShowCommands(); Summarise();
        if (view.Row?.Key == tab.Row.Key && view.Body.Shown == tab.Row.Key) { view.Update(tab.Row); return; }
        await view.ShowAsync(tab.Row, tab.Offset);
    }
    ReaderView Second()
    {
        var view = new ReaderView(Desk, this) { Ground = shades.Shade(readFrame), Searched = () => aside?.Words ?? [] }.Id("Reader.Tab"); stage.Children.Add(view);
        view.WholeSubject += OpenSubject; view.OpenAnswer += r => _ = OpenMessageAsync(r.Key);
        view.SurfaceKey += (_, e) => { if (Press(e.Key, e.Modifiers, PressFrom.Reader)) e.Handled = true; };
        // As in a window of its own: it counts as read once it is on screen, and "Mark as unread" is not undone by coming back to it.
        view.Displayed += r => { if (mails.FirstOrDefault(m => m.Row.Key == r.Key) is not { Seen: false } tab) return; tab.Seen = true; if (r.Header.Unread && Pref.MarkRead != MarkRead.Never) _ = Desk.SetUnreadAsync([r], false, true); };
        return view;
    }
    async Task KeepOffsetAsync() { if (aside is { } was && second is { } view && view.Row?.Key == was.Row.Key && view.Body.Shown == was.Row.Key) was.Offset = await view.OffsetAsync(); }
    /// <summary>Puts the tab's email out of sight. Its tab stays.</summary>
    void Uncover() { turning++; DropNews(); if (aside == null) return; _ = KeepOffsetAsync(); aside = null; if (second != null) second.Visibility = Visibility.Collapsed; }
    internal void CloseTab(MailTab tab)
    {
        if (!mails.Remove(tab)) return;
        tabs.Children.Remove(tab.Tab); bool shown = aside == tab; if (shown) { Uncover(); ReturnToReader(); }
        if (mails.Count == 0) DropSecond();
        Mark();
        if (shown && list.SelectedItems.Count == 1) list.FocusRow(list.SelectedItem!);
    }
    void DropSecond() { if (second is not { } view) return; second = null; stage.Children.Remove(view); view.Dispose(); }
    void ClearTabs() { turning++; DropNews(); aside = null; foreach (var m in mails) tabs.Children.Remove(m.Tab); mails.Clear(); DropSecond(); }
    /// <summary>An email that was moved or deleted with a command takes its tab along, as it takes the window it had to itself.</summary>
    internal async Task LeaveTabAsync(MessageRow before)
    {
        if (mails.FirstOrDefault(m => m.Row.Key == before.Key) is { } tab && (await Desk.Work.Mailbox.HeaderAsync(before.Key, CancellationToken.None))?.FolderId != before.Header.FolderId) CloseTab(tab);
    }
    /// <summary>Flags, categories and read marks change in the tab as they change in the list. An email that is gone for good leaves no empty tab behind.</summary>
    async Task FollowTabsAsync(MailboxChange change)
    {
        foreach (var tab in mails.Where(m => change.Updated.Contains(m.Row.Key) || change.Removed.Contains(m.Row.Key)).ToArray())
        {
            var now = await Desk.Work.Mailbox.HeaderAsync(tab.Row.Key, CancellationToken.None); if (!mails.Contains(tab)) continue;
            if (now == null) { CloseTab(tab); continue; }
            tab.Row = tab.Row with { Header = now }; if (second?.Row?.Key == tab.Row.Key) second.Update(tab.Row);
            if (aside == tab) ShowCommands();
        }
    }
}
