using System.Windows.Input;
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
        // Ctrl+W closes what is in front, one after the other, and never Correspo itself.
        main.Press(Key.W, ModifierKeys.Control, MainWindow.PressFrom.Reader); s.Check(await World.SoonAsync(() => main.Mails.Count == 0 && main.Reader.IsVisible), "Ctrl+W closes the tab of an email");
        World.Click(main.CommandButton(MailCommand.New)); var draft = await main.ComposerAsync(); draft.SubjectBox.Text = "Kept by Ctrl+W"; await World.SettleAsync(300); main.Press(Key.W, ModifierKeys.Control, MainWindow.PressFrom.Editor);
        s.Check(await World.SoonAsync(() => main.Drafts.Count == 0) && (await w.Desk.Work.Drafts.AllAsync(default)).Any(d => d.Subject == "Kept by Ctrl+W"), "of a draft too, and the draft is kept");
        World.Click(World.ById<Button>(main, "Tab.Calendar")); await World.SettleAsync(400); main.Press(Key.W, ModifierKeys.Control, MainWindow.PressFrom.List); await World.SettleAsync(300); s.Check(main.Reader.IsVisible, "and the calendar");
        main.Press(Key.W, ModifierKeys.Control, MainWindow.PressFrom.List); await World.SettleAsync(200); s.Check(main.IsVisible && main.Reader.IsVisible, "With only the Mail tab left it does nothing");
        // The middle button of the mouse on an email of the list.
        var target = main.Rows.First(r => !r.Key.IsLocalDraft && r != main.List.SelectedItem && main.List.ItemContainerGenerator.ContainerFromItem(r) is ListBoxItem { IsVisible: true }); var kept = main.List.SelectedItem; var line = World.All<TextBlock>((ListBoxItem)main.List.ItemContainerGenerator.ContainerFromItem(target)).First();
        line.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Middle) { RoutedEvent = UIElement.PreviewMouseDownEvent, Source = line });
        s.Check(await World.SoonAsync(() => main.Mails.Count == 1 && main.TabReader?.Row?.Key == target.Key) && main.List.SelectedItem == kept, "The middle button opens an email of the list in a new tab, and the list stays as it is");
        await CarriedAsync(s, w);
        s.Equal(0, World.Unhandled.Count, "no unhandled errors with tabs");
    }

    internal static DragEventArgs Carry(UIElement on, IDataObject what, RoutedEvent how)
    {
        var e = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, [what, DragDropKeyStates.LeftMouseButton, DragDropEffects.All, on, new Point(5, 5)], null)!;
        e.RoutedEvent = how; on.RaiseEvent(e); return e;
    }
    /// <summary>Something that is carried over the tabs. The mouse itself does this in "Dragging by hand".</summary>
    static async Task CarriedAsync(Suite s, World w)
    {
        var main = w.Main; string file = Path.Combine(s.Folder("carried"), "Site plan.pdf"); File.WriteAllBytes(file, [1, 2, 3]); IDataObject plan = new DataObject(DataFormats.FileDrop, new[] { file }); int pause = (int)TabRest.Pause.TotalMilliseconds;
        World.Click(main.CommandButton(MailCommand.New)); var draft = await main.ComposerAsync(); draft.SubjectBox.Text = "For the plan"; await World.SettleAsync(200); var tab = main.Drafts.Single().Tab; var mail = World.ById<Button>(main, "Tab.Mail"); World.Click(mail); await World.SettleAsync(300);
        s.Check(main.Compose == null && main.Reader.IsVisible, "a draft waits behind the Mail tab");
        Carry(tab, plan, DragDrop.DragEnterEvent); s.Check(TabRest.GetHeld(tab) && main.Compose == null, "a file carried onto its tab shades it, and nothing opens yet");
        Carry(tab, plan, DragDrop.DragLeaveEvent); await Task.Delay(pause + 250); s.Check(main.Compose == null && !TabRest.GetHeld(tab), "carried on over it, the tab stays closed");
        // The picture can take longer than the tab rests, so it is only shaded for that.
        TabRest.SetHeld(tab, true); await World.ShotAsync(main, Path.Combine(s.Evidence, "tab-held.png")); TabRest.SetHeld(tab, false);
        // From the icon of the tab to its words: left and entered in one breath.
        Carry(tab, plan, DragDrop.DragEnterEvent); await Task.Delay(120); Carry(tab, plan, DragDrop.DragLeaveEvent); Carry(tab, plan, DragDrop.DragEnterEvent); s.Check(await World.SoonAsync(() => main.Compose == draft && draft.IsVisible), "resting on it brings the draft up"); s.Check(TabRest.GetHeld(tab), "while the file is still held");
        Carry(tab, plan, DragDrop.DragLeaveEvent); await World.SettleAsync(100); s.Check(Carry(draft, plan, DragDrop.DragOverEvent).Effects == DragDropEffects.Copy, "the draft takes the file"); Carry(draft, plan, DragDrop.DropEvent); s.Check(await World.SoonAsync(() => World.All<AttachmentStrip>(draft).Single().Items.Any(a => a.Name == "Site plan.pdf")), "and has it once it is let go");
        // Let go on the tab itself, before it opened.
        World.Click(mail); await World.SettleAsync(300); string second = Path.Combine(Path.GetDirectoryName(file)!, "Samples.pdf"); File.WriteAllBytes(second, [4, 5]); IDataObject samples = new DataObject(DataFormats.FileDrop, new[] { second });
        s.Check(Carry(tab, samples, DragDrop.DragOverEvent).Effects == DragDropEffects.Copy, "the tab of a draft takes a file itself"); Carry(tab, samples, DragDrop.DropEvent); s.Check(await World.SoonAsync(() => main.Compose == draft && World.All<AttachmentStrip>(draft).Single().Items.Any(a => a.Name == "Samples.pdf")), "it opens and has the file"); await Task.Delay(pause + 100); s.Check(!TabRest.GetHeld(tab), "and is no longer shaded");
        // Let go on a tab whose draft isn't in memory. Only a few are kept there.
        var rest = main.Drafts.Single(); var id = rest.Id; for (int i = 0; i < 4; i++) { World.Click(main.CommandButton(MailCommand.New)); var more = await main.ComposerAsync(main.Compose); more.SubjectBox.Text = "Another " + i; await World.SettleAsync(250); }
        await World.SoonAsync(() => rest.View == null); s.Check(rest.View == null, "with four newer drafts the first one is no longer in memory"); string third = Path.Combine(Path.GetDirectoryName(file)!, "Late.pdf"); File.WriteAllBytes(third, [6, 7, 8]);
        Carry(tab, new DataObject(DataFormats.FileDrop, new[] { third }), DragDrop.DropEvent); s.Check(await World.SoonAsync(() => main.Compose is { Ready: true } c && c.Id == id && World.All<AttachmentStrip>(c).Single().Items.Any(a => a.Name == "Late.pdf")), "a file let go on its tab waits until it is read, and is attached", string.Join(", ", main.Compose is { } now ? World.All<AttachmentStrip>(now).Single().Items.Select(a => a.Name) : []));
        draft = main.Compose!; s.Check(World.All<AttachmentStrip>(draft).Single().Items.Count == 3, "beside the two it had"); int stored = 0; for (int i = 0; i < 30 && stored != 3; i++) { await Task.Delay(100); stored = (await w.Desk.Work.Drafts.GetAsync(id, default))?.Attachments.Count ?? 0; } s.Equal(3, stored, "and saved with them");
        foreach (var more in main.Drafts.Where(d => d != rest).ToList()) await main.CloseDraftAsync(more); World.Click(tab); await World.SettleAsync(300);
        // Any tab, and anything that is carried.
        var row = main.Rows.First(r => !r.Key.IsLocalDraft); IDataObject letter = new DataObject(typeof(MessageRow[]), new[] { row.Row }); var email = main.Mails.Single().Tab;
        s.Check(Carry(email, letter, DragDrop.DragOverEvent).Effects == DragDropEffects.None, "the tab of an email takes nothing"); s.Check(await World.SoonAsync(() => main.Aside == main.Mails.Single()), "but comes up under an email that is carried"); Carry(email, letter, DragDrop.DragLeaveEvent);
        Carry(tab, new DataObject(DataFormats.UnicodeText, "words"), DragDrop.DragOverEvent); s.Check(await World.SoonAsync(() => main.Compose == draft), "words from another program bring a draft up as well"); Carry(tab, letter, DragDrop.DragLeaveEvent); await World.SettleAsync(60);
        var calendar = World.ById<Button>(main, "Tab.Calendar"); Carry(calendar, letter, DragDrop.DragOverEvent); s.Check(await World.SoonAsync(() => TabShape.GetChosen(calendar)), "the calendar too"); Carry(calendar, letter, DragDrop.DragLeaveEvent); World.Click(mail); await World.SettleAsync(300);
        await main.CloseDraftAsync(main.Drafts.Single()); await World.SettleAsync(200);
    }
}
