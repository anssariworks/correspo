using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Emails in tabs of their own: what stays as it was behind them, what their commands act on, and what is left when they close.</summary>
sealed class TabChecks : IChecks
{
    public string Area => "Emails in tabs";
    public int Minimum => 20;
    public int Order => 26;

    public async Task RunAsync(Suite s)
    {
        await using var w = await World.OpenAsync(s, "tabs", prefs: p => p.Theme = "Light"); await w.IndexedAsync(); var main = w.Main;
        main.ShowLatest(); await World.UntilAsync(() => main.Place.Filter == BoxFilter.Inbox && main.Rows.Count > 20, "the Inbox"); await World.SettleAsync(400);
        main.List.SelectedItem = main.Rows[6]; await World.UntilAsync(() => main.Reader.Body.Shown == main.Rows[6].Key, "the email chosen in the list"); await World.SettleAsync(300);
        var chosen = (MessageItem)main.List.SelectedItem!; var place = main.Place; double top = main.List.Offset; bool Behind() => main.List.SelectedItem == chosen && main.Place.Scope == place.Scope && main.Place.Selected == place.Selected && Math.Abs(main.List.Offset - top) < 1;
        var unread = main.Rows.First(r => r.Header.Unread && r != chosen && !r.Key.IsLocalDraft); var other = main.Rows.First(r => !r.Header.Unread && r != chosen && r.Header.Subject != unread.Header.Subject);
        Button Tab(MessageItem i) => main.Mails.Single(m => m.Row.Key == i.Key).Tab;

        var menu = Commands.Menu(main, [unread.Row]).OfType<MenuItem>().ToList(); var entry = menu.FirstOrDefault(m => m.Header as string == "Open in new tab");
        s.Check(entry is { Icon: not null, IsEnabled: true }, "the menu of an email offers a new tab, with an icon", string.Join(", ", menu.Select(m => m.Header)));
        s.Check(menu.All(m => m.Icon != null), "every line of that menu has an icon", string.Join(", ", menu.Where(m => m.Icon == null).Select(m => m.Header)));
        World.Click(entry!); await World.UntilAsync(() => main.TabReader?.Body.Shown == unread.Key, "the email in its tab"); await World.SettleAsync(200);
        s.Check(main.Aside?.Row.Key == unread.Key && main.TabReader!.IsVisible && !main.Reader.IsVisible, "it opens in front, in a tab with its subject", AutomationProperties.GetName(Tab(unread)));
        s.Check(Behind(), "the list and the email chosen in it stay as they were", main.Aim());
        s.Check(await World.SoonAsync(() => main.Rows.Any(r => r.Key == unread.Key && !r.Header.Unread)), "being read there marks it as read"); await World.ShotAsync(main, Path.Combine(s.Evidence, "tab-light.png"));

        await main.OpenTabAsync(unread.Row); s.Equal(1, main.Mails.Count, "the same email again doesn't get a second tab");
        var view = main.TabReader; await main.OpenTabAsync(other.Row); await World.UntilAsync(() => main.TabReader!.Body.Shown == other.Key, "the second tab");
        s.Check(main.Mails.Count == 2 && main.TabReader == view, "ten tabs need one reader: the second one uses that of the first");
        World.Click(Tab(unread)); await World.UntilAsync(() => main.TabReader!.Body.Shown == unread.Key, "the first tab again"); s.Check(main.Aside?.Row.Key == unread.Key, "a click on a tab shows its email");

        // The commands of the window mean the email that is on screen.
        await Commands.RunAsync(main, MailCommand.ToggleFlag, main.Chosen); bool flagged = await World.SoonAsync(() => main.Rows.Any(r => r.Key == unread.Key && r.Header.Flag.State == FlagState.Flagged)); s.Check(flagged && main.Rows.All(r => r.Key != chosen.Key || r.Header.Flag.State == chosen.Header.Flag.State), "Flag means the email in the tab, not the one in the list");
        World.Click(main.CommandButton(MailCommand.Reply)); var reply = await main.ComposerAsync(); await World.SettleAsync(200); s.Check(reply.To.People.Any(p => p.Same(unread.Header.From.Address)), "Reply answers the email in the tab", string.Join(", ", reply.To.People.Select(p => p.Address)));
        s.Check(main.Mails.Count == 2 && main.Drafts.Count == 1, "the answer has a tab beside them"); await main.CloseDraftAsync(main.Drafts.Single()); await World.SettleAsync(200);
        World.Click(Tab(unread)); await World.SettleAsync(300); World.Click(main.CommandButton(MailCommand.Delete)); s.Check(await World.SoonAsync(() => main.Mails.All(m => m.Row.Key != unread.Key) && main.Rows.All(r => r.Key != unread.Key)), "deleting it there closes its tab", string.Join(", ", main.Mails.Select(m => m.Row.Header.Subject)));
        s.Check(main.Rows.Any(r => r.Key == chosen.Key) && (main.List.SelectedItem as MessageItem)?.Key == chosen.Key, "and the email chosen in the list is still there and chosen", main.Aim());

        // The way back.
        World.Click(Tab(other)); await World.SettleAsync(300); World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(300);
        s.Check(main.Aside == null && main.Reader.IsVisible && main.Reader.Row?.Key == chosen.Key && main.Mails.Count == 1, "the Mail tab leads back to the email of the list, and the tab stays");
        World.Click(Tab(other)); await World.SettleAsync(300); var close = World.All<Button>(Tab(other)).Single(b => b != Tab(other)); World.Click(close); await World.SettleAsync(300);
        s.Check(main.Mails.Count == 0 && main.TabReader == null && main.Reader.IsVisible, "its cross closes it, and the last one takes its reader along");

        await main.OpenTabAsync(other.Row); await World.SettleAsync(300); var next = main.Rows.First(r => r.Key != chosen.Key && r.Key != other.Key && !r.Key.IsLocalDraft); main.List.SelectedItem = next; await World.UntilAsync(() => main.Reader.Body.Shown == next.Key, "the next email");
        s.Check(main.Aside == null && main.Reader.IsVisible && main.Mails.Count == 1, "an email chosen in the list comes to the front");
        await w.Desk.Work.Provider.ApplyAsync(new MailChange.Purge([other.Key]), default); await w.Desk.Work.Mailbox.SyncAsync(default); s.Check(await World.SoonAsync(() => main.Mails.Count == 0), "an email deleted elsewhere for good leaves no empty tab behind");
        await main.OpenTabAsync(next.Row); await World.SettleAsync(300); World.Click(World.ById<Button>(main, "Tab.Calendar")); await World.SettleAsync(600); s.Check(main.Mails.Count == 1 && main.Aside?.Row.Key == next.Key, "the calendar comes in front of it");
        World.Click(Tab(next)); await World.SettleAsync(400); s.Check(main.TabReader!.IsVisible && main.TabReader.Row?.Key == next.Key, "and its tab leads back to it");
        s.Equal(0, World.Unhandled.Count, "no unhandled errors with tabs");
    }
}
