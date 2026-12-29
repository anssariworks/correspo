
namespace Correspo.Shell;

public enum MailCommand
{
    New, NewMeeting, NewOnline, Reply, ReplyAll, Forward, ForwardAsAttachment, ReplyWithMeeting,
    Delete, DeletePermanently, BringBack, Archive, Junk, Move, Copy, ToggleRead, MarkRead, MarkUnread, ToggleFlag, Flag, Complete, ClearFlag, Categorise,
    Open, OpenTab, Recall, Resend, Print, SaveAs, Source, WholeSubject, FindFromSender, Undo
}

/// <summary>Every mail command in one place. A command acts on exactly the rows passed in, whichever window or menu started it.</summary>
public static class Commands
{
    static Capability Needs(MailCommand c) => c switch
    {
        MailCommand.Delete or MailCommand.DeletePermanently => Capability.Delete,
        MailCommand.Archive or MailCommand.Junk or MailCommand.Move or MailCommand.BringBack or MailCommand.Copy => Capability.Move,
        MailCommand.ToggleRead or MailCommand.MarkRead or MailCommand.MarkUnread or MailCommand.ToggleFlag or MailCommand.Flag or MailCommand.Complete or MailCommand.ClearFlag or MailCommand.Categorise => Capability.ChangeState,
        MailCommand.Recall => Capability.Recall,
        MailCommand.NewMeeting or MailCommand.NewOnline or MailCommand.ReplyWithMeeting => Capability.Calendar,
        _ => Capability.None
    };
    /// <summary>Null when the command can run on these rows, otherwise a sentence saying why it can't.</summary>
    public static string? Obstacle(Desk desk, MailCommand command, IReadOnlyList<MessageRow> rows)
    {
        if (!desk.Connected) return "The mailbox is still opening.";
        if (command is MailCommand.New or MailCommand.Undo) return null;
        bool drafts = rows.Any(r => r.Key.IsLocalDraft);
        if (command == MailCommand.Delete && rows.Count > 0 && rows.All(r => r.Key.IsLocalDraft)) return null;
        if (desk.Obstacle(Needs(command)) is { } why) return why;
        if (command == MailCommand.NewOnline) return CalendarBook.For(desk).MeetsOnline() ? null : MeetingWindow.NoMeetings;
        if (command == MailCommand.NewMeeting) return null;
        // Two accounts can be with services that differ in what they offer.
        if (Needs(command) != Capability.None && rows.Select(r => r.Key.Account).Distinct().Select(a => desk.Obstacle(Needs(command), a)).FirstOrDefault(w => w != null) is { } no) return no;
        if (rows.Count == 0) return "Select a message first.";
        if (drafts && command is not (MailCommand.Delete or MailCommand.Open or MailCommand.OpenTab or MailCommand.WholeSubject)) return "This is a draft. Open it to edit or send it.";
        if (command == MailCommand.BringBack && !rows.All(r => desk.Deleted(r.Header))) return "Only messages in Deleted Items can be brought back.";
        if (rows.Count > 1 && command is MailCommand.Reply or MailCommand.ReplyAll or MailCommand.Recall or MailCommand.Resend or MailCommand.Print or MailCommand.Source or MailCommand.ReplyWithMeeting or MailCommand.WholeSubject or MailCommand.FindFromSender)
            return "Select one message for this.";
        if (command == MailCommand.Recall && !rows[0].Header.Outgoing) return "Only messages you sent can be recalled.";
        if (command == MailCommand.Resend) return !rows[0].Header.Outgoing ? "Only messages you sent can be sent again."
            : desk.Work.Folder(rows[0].Key.Account, FolderKind.Outbox)?.Id == rows[0].Header.FolderId ? "This message hasn't been sent yet." : rows[0].Header.Kind != ItemKind.Mail ? "Invitations and answers to them can't be sent again. Update the meeting instead." : null;
        if (command == MailCommand.WholeSubject && rows[0].SubjectId.Length == 0) return NoSubject;
        return null;
    }
    /// <summary>Said where the correspondence of an invitation, or of mail without a subject, is asked for: such mail belongs to no subject folder.</summary>
    internal const string NoSubject = "This email isn't part of a subject.";

    public static async Task RunAsync(FrameWindow window, MailCommand command, IReadOnlyList<MessageRow> rows, FrameworkElement? anchor = null)
    {
        var desk = window.Desk;
        if (Obstacle(desk, command, rows) is { } why) { desk.Say(why); return; }
        switch (command)
        {
            case MailCommand.New: await desk.ComposeAsync(window, ComposeMode.New, null, rows.FirstOrDefault()?.Key.Account ?? (window as MainWindow)?.Viewed); break;
            case MailCommand.Reply: await desk.ComposeAsync(window, ComposeMode.Reply, rows[0]); break;
            case MailCommand.ReplyAll: await desk.ComposeAsync(window, ComposeMode.ReplyAll, rows[0]); break;
            case MailCommand.Forward when rows.Count == 1: await desk.ComposeAsync(window, ComposeMode.Forward, rows[0]); break;
            case MailCommand.Forward or MailCommand.ForwardAsAttachment: await ForwardAttachedAsync(window, rows); break;
            case MailCommand.Delete: await desk.DeleteAsync(window, rows, false); break;
            case MailCommand.DeletePermanently: await desk.DeleteAsync(window, rows, true); break;
            case MailCommand.BringBack: await desk.BringBackAsync(rows); break;
            case MailCommand.Archive: await desk.MoveAsync(rows, FolderKind.Archive, "Archived"); break;
            case MailCommand.Junk: await (InJunk(desk, rows) ? desk.MoveAsync(rows, FolderKind.Inbox, "Moved to Inbox") : desk.MoveAsync(rows, FolderKind.Junk, "Moved to Junk Email")); break;
            case MailCommand.Move: if (FolderPicker.Ask(window, "Move to folder", rows[0].Key.Account) is { } to) await desk.MoveAsync(rows, to); break;
            case MailCommand.Copy: if (FolderPicker.Ask(window, "Copy to folder", rows[0].Key.Account) is { } copy) await desk.CopyAsync(rows, copy); break;
            case MailCommand.ToggleRead: await desk.SetUnreadAsync(rows, !rows.Any(r => r.Header.Unread)); break;
            case MailCommand.MarkRead: await desk.SetUnreadAsync(rows, false); break;
            case MailCommand.MarkUnread: await desk.SetUnreadAsync(rows, true); break;
            // Outlook's quick flag: none becomes flagged for today, flagged becomes complete.
            case MailCommand.ToggleFlag: await desk.SetFlagAsync(rows, rows[0].Header.Flag.State == FlagState.Flagged ? new(FlagState.Complete) : new(FlagState.Flagged, EndOf(desk.Work.Now))); break;
            case MailCommand.Complete: await desk.SetFlagAsync(rows, new(FlagState.Complete)); break;
            case MailCommand.ClearFlag: await desk.SetFlagAsync(rows, FollowUp.None); break;
            case MailCommand.Flag: if (anchor != null) Pop(anchor, FlagMenu(window, rows)); break;
            case MailCommand.Categorise: if (anchor != null) Pop(anchor, CategoryMenu(window, rows)); break;
            case MailCommand.Open:
                foreach (var r in rows.Take(10)) if (await desk.WriteOnAsync(r)) { } else MessageWindow.Open(desk, r, (window as MainWindow)?.Searched());
                break;
            case MailCommand.OpenTab:
                foreach (var r in rows.Take(10)) if (await desk.WriteOnAsync(r)) { } else if (Owner(window) is { } main) await main.OpenTabAsync(r);
                break;
            case MailCommand.Resend: await desk.ComposeAsync(window, ComposeMode.Resend, rows[0]); break;
            case MailCommand.Recall: await Recall.AskAsync(window, rows[0]); break;
            case MailCommand.Print: await PrintWindow.OpenAsync(window, rows[0]); break;
            case MailCommand.SaveAs: await SaveAsync(window, rows); break;
            case MailCommand.Source: MessageSource.Show(desk, window, rows[0]); break;
            case MailCommand.NewMeeting: Meetings.New(window, null); break;
            case MailCommand.NewOnline: Meetings.New(window, null, true); break;
            case MailCommand.ReplyWithMeeting: Meetings.New(window, rows[0]); break;
            case MailCommand.WholeSubject: Owner(window)?.OpenSubject(rows[0]); break;
            case MailCommand.FindFromSender: Owner(window)?.Find($"from:{Quote(rows[0].Header.From.Address)}"); break;
            case MailCommand.Undo: await desk.UndoAsync(); return;
        }
        await desk.Guard(ThenAsync, "The window could not follow what you did.");
        async Task ThenAsync()
        {
            if (window is MessageWindow own && rows.Count == 1 && command != MailCommand.Copy && Needs(command) is Capability.Delete or Capability.Move) await own.LeaveAsync(rows[0]);
            if (window is MainWindow home && command != MailCommand.Copy && Needs(command) is Capability.Delete or Capability.Move) foreach (var r in rows) await home.LeaveTabAsync(r);
        }
    }
    /// <summary>In Junk Email the same command says the opposite and brings the mail back.</summary>
    static bool InJunk(Desk desk, IReadOnlyList<MessageRow> rows) => rows.Count > 0 && rows.All(r => desk.Work.Folder(r.Key.Account, FolderKind.Junk)?.Id == r.Header.FolderId);
    static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;
    static MainWindow? Owner(FrameWindow window)
    {
        var main = window as MainWindow ?? Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(m => m.Desk == window.Desk);
        if (main != window) main?.Activate();
        return main;
    }
    static DateTimeOffset EndOf(DateTimeOffset day) => new(day.Date.AddHours(17), day.Offset);

    public static IEnumerable<Control> Menu(FrameWindow window, IReadOnlyList<MessageRow> rows)
    {
        var desk = window.Desk;
        MenuItem Item(string name, MailCommand c, string keys = "", UIElement? icon = null)
        {
            var why = Obstacle(desk, c, rows);
            return Option(name, () => _ = RunAsync(window, c, rows), keys, enabled: why == null, icon: icon, why: why).Id("Menu." + c);
        }
        MenuItem Group(string name, IEnumerable<Control> items, MailCommand c)
        {
            var why = Obstacle(desk, c, rows); var g = new MenuItem { Header = name, IsEnabled = why == null }.Signed();
            if (why != null) { g.ToolTip = why; ToolTipService.SetShowOnDisabled(g, true); }
            foreach (var i in items) g.Items.Add(i);
            return g.Id("Menu." + c);
        }
        if (rows is [{ Key: { IsLocalDraft: true, DraftId: var planned } }] && desk.Work.Outbox.Pending.Any(p => p.Draft == planned && p.Scheduled))
        {
            yield return Option("Send now", () => _ = SendTimes.MoveAsync(desk, planned, null)).Id("Menu.SendNow"); yield return Option("Change time…", () => _ = SendTimes.AskAsync(window, planned)).Id("Menu.SendTime");
            yield return Option("Cancel and edit", () => _ = SendTimes.EditAsync(desk, planned)).Id("Menu.SendEdit"); yield return new Separator();
        }
        yield return Item(rows is [var single] && (single.Key.IsLocalDraft || desk.Writable(single)) ? "Open draft" : "Open in new window", MailCommand.Open, "Ctrl+O");
        if (!(rows is [var alone] && (alone.Key.IsLocalDraft || desk.Writable(alone))) && (window as MainWindow)?.InTab(rows) != true) yield return Item("Open in new tab", MailCommand.OpenTab, window is MainWindow ? "Ctrl+Click" : "", MailIcons.Tab(16));
        yield return Item("Whole correspondence", MailCommand.WholeSubject);
        yield return new Separator();
        yield return Item("Reply", MailCommand.Reply, "Ctrl+R", MailIcons.Reply(16));
        yield return Item("Reply All", MailCommand.ReplyAll, "Ctrl+Shift+R", MailIcons.ReplyAll(16));
        yield return Item("Forward", MailCommand.Forward, "Ctrl+Shift+F", MailIcons.Forward(16));
        yield return Item("Forward as attachment", MailCommand.ForwardAsAttachment, "Ctrl+Alt+F");
        yield return Item("Reply with meeting", MailCommand.ReplyWithMeeting, "Ctrl+Alt+R");
        yield return new Separator();
        bool unread = rows.Any(r => r.Header.Unread);
        yield return unread ? Item("Mark as read", MailCommand.MarkRead, "Ctrl+Q") : Item("Mark as unread", MailCommand.MarkUnread, "Ctrl+U");
        yield return Group("Follow up", FlagMenu(window, rows), MailCommand.Flag);
        yield return Group("Categorise", CategoryMenu(window, rows), MailCommand.Categorise);
        yield return new Separator();
        // Whoever opens this menu in Deleted Items is looking for the way out of it.
        if (rows.Count > 0 && rows.All(r => !r.Key.IsLocalDraft && desk.Deleted(r.Header))) yield return Item("Bring back", MailCommand.BringBack);
        yield return Item("Archive", MailCommand.Archive, "Backspace");
        yield return Item("Move to…", MailCommand.Move, "Ctrl+Shift+V");
        yield return Item("Copy to…", MailCommand.Copy, "Ctrl+Shift+Y");
        yield return Item(InJunk(desk, rows) ? "Not junk" : "Mark as junk", MailCommand.Junk, "Ctrl+Alt+J");
        yield return Item("Delete", MailCommand.Delete, "Delete").Red();
        yield return new Separator();
        if (rows.Count == 1 && rows[0].Header.Outgoing) { yield return Item("Recall this message…", MailCommand.Recall); yield return Item("Resend this message…", MailCommand.Resend); }
        yield return Item("Find messages from this person", MailCommand.FindFromSender);
        yield return Item("Save as…", MailCommand.SaveAs, "F12");
        yield return Item("Print…", MailCommand.Print, "Ctrl+P");
        yield return Item("Message details", MailCommand.Source);
    }
    public static IEnumerable<Control> FlagMenu(FrameWindow window, IReadOnlyList<MessageRow> rows)
    {
        var desk = window.Desk; var today = EndOf(desk.Work.Now);
        void Set(FollowUp f) => _ = desk.SetFlagAsync(rows, f);
        int toFriday = ((int)DayOfWeek.Friday - (int)today.DayOfWeek + 7) % 7;
        // Insert flags for today, and marks a flagged message complete.
        bool flagged = rows.Count > 0 && rows[0].Header.Flag.State == FlagState.Flagged;
        yield return Option("Today", () => Set(new(FlagState.Flagged, today)), flagged ? "" : "Insert");
        yield return Option("Tomorrow", () => Set(new(FlagState.Flagged, today.AddDays(1))));
        yield return Option("This week", () => Set(new(FlagState.Flagged, today.AddDays(toFriday))));
        yield return Option("Next week", () => Set(new(FlagState.Flagged, today.AddDays(toFriday + 7))));
        yield return Option("No date", () => Set(new(FlagState.Flagged)));
        yield return Option("Choose a date…", () => { if (DateDialog.Ask(window, "Follow up", rows[0].Header.Flag) is { } f) Set(f); });
        yield return new Separator();
        yield return Option("Mark complete", () => Set(new(FlagState.Complete)), flagged ? "Insert" : "");
        yield return Option("Clear flag", () => Set(FollowUp.None));
    }
    public static IEnumerable<Control> CategoryMenu(FrameWindow window, IReadOnlyList<MessageRow> rows)
    {
        var desk = window.Desk;
        var used = rows.SelectMany(r => r.Header.Categories).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Category.Standard.Select(c => c.Name).Concat(used).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            bool on = rows.All(r => r.Header.Categories.Contains(name, StringComparer.OrdinalIgnoreCase));
            yield return Option(name, () => _ = desk.SetCategoriesAsync(rows, name, !on), check: on, icon: new Border { Width = 12, Height = 12, CornerRadius = new(6), Background = Category.Brush(name) });
        }
        yield return new Separator();
        yield return Option("New category…", () =>
        {
            var name = Dialog.Prompt(window, "New category", "Category name", accept: "Add", problem: t => string.IsNullOrWhiteSpace(t) ? "Enter a name." : t.Contains(',') || t.Contains(';') ? "A name can't contain a comma or semicolon." : null);
            if (name != null) _ = desk.SetCategoriesAsync(rows, name.Trim(), true);
        });
    }

    static async Task ForwardAttachedAsync(FrameWindow window, IReadOnlyList<MessageRow> rows)
    {
        var desk = window.Desk;
        await desk.ComposeAsync(window, ComposeMode.New, null, rows[0].Key.Account, adjust: async draft =>
        {
            var files = new List<DraftAttachment>();
            foreach (var r in rows)
            {
                var name = SubjectText.Display(r.Header.Subject); if (name.Length == 0) name = "Message";
                var a = await desk.Work.Drafts.AttachBytesAsync(Files.SafeName(name + ".eml"), "message/rfc822", await desk.ExportAsync(r, desk.Work.Life), false, null, desk.Work.Life);
                files.Add(a with { Kind = AttachmentKind.Message });
            }
            return draft with { Attachments = [.. draft.Attachments, .. files], Subject = rows.Count == 1 ? "FW: " + SubjectText.Display(rows[0].Header.Subject) : "" };
        });
    }
    internal static async Task SaveAsync(FrameWindow window, IReadOnlyList<MessageRow> rows)
    {
        var desk = window.Desk;
        string Name(MessageRow r) => Files.Titled(r.Header.Subject, ".eml");
        string? target; var naming = Naming.Of(rows[0].Header, desk.Pref)!;
#if CHECKS
        if (AttachmentStrip.SavePath != null) target = AttachmentStrip.SavePath(rows.Count == 1 ? Name(rows[0]) : ""); else
#endif
            target = rows.Count == 1 ? FilePick.Save(window, "Save message", Name(rows[0]), "Email message (*.eml)|*.eml|PDF (*.pdf)|*.pdf|Text only (*.txt)|*.txt", naming) : FilePick.Folder(window, "Save messages", naming);
        string Named(MessageRow r) { var n = Naming.Of(r.Header, desk.Pref)!; (n.Dated, n.Signed) = (naming.Dated, naming.Signed); return n.Apply(Name(r)); }
        if (target == null) return;
        await desk.Guard(async () =>
        {
            if (rows.Count == 1 && target.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) await PrintWindow.PdfAsync(window, rows[0], target);
            else if (rows.Count == 1 && target.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) await File.WriteAllTextAsync(target, await PrintWindow.TextAsync(desk, rows[0]), new System.Text.UTF8Encoding(true), desk.Work.Life);
            else foreach (var r in rows) { string to = rows.Count == 1 ? target : Files.Free(target, Named(r)); await File.WriteAllBytesAsync(to, await desk.ExportAsync(r, desk.Work.Life)); if (rows.Count > 1) await desk.Saved.NoteAsync(desk.Saved.Code(), to, null, r.Header); }
            if (rows.Count == 1) await desk.Saved.NoteAsync(desk.Saved.Code(), target, null, rows[0].Header);
            if (rows.Count == 1) FileManager.Offer(desk, window, "Saved " + Path.GetFileName(target), target); else desk.Say("Saved " + Plural(rows.Count, "message"));
        }, "Could not save the message.");
    }
}

/// <summary>Searchable folder tree. Shows folders of one account, because mail can't move between accounts.</summary>
public static class FolderPicker
{
#if CHECKS
    internal static Func<IReadOnlyList<MailFolder>, MailFolder?>? Choose;
#endif
    public static MailFolder? Ask(FrameWindow owner, string title, string account, bool make = true)
    {
        var work = owner.Desk.Work;
        List<(MailFolder Folder, int Depth)> All() => Folders.Ordered(work.Mailbox.Folders.Where(f => f.Account == account && f.Kind is not (FolderKind.Outbox or FolderKind.Drafts))).ToList();
        var folders = All();
#if CHECKS
        if (Choose != null) return Choose(folders.Select(f => f.Folder).ToList());
#endif
        var d = new Dialog(owner, title, 420);
        var filter = new TextBox().Id("Folders.Query"); d.Put(Tools.SearchField(filter, "Find a folder", () => { filter.Clear(); filter.Focus(); })); Ghost.On(filter, _ => folders.Select(f => f.Folder.Name));
        var list = d.Put(new ListBox { Height = 320, BorderThickness = new(0), Background = Brushes.Transparent, ItemContainerStyle = (Style)Application.Current.FindResource("Suggestion") }.Named("Folders"), 10);
        void Fill()
        {
            list.Items.Clear();
            foreach (var (f, depth) in folders.Where(x => x.Folder.Name.Contains(filter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)))
            {
                var icon = Symbol(Folders.Glyph(f.Kind), "Accent", 15); icon.Margin = new(8 + (filter.Text.Length == 0 ? depth * 16 : 0), 0, 9, 0);
                var row = Line(icon, LabelText(f.Name)); row.Margin = new(0, 6, 0, 6);
                list.Items.Add(new ListBoxItem { Content = row, Tag = f, Style = (Style)Application.Current.FindResource("Suggestion") }.Named(f.Name));
            }
            list.SelectedIndex = list.Items.Count > 0 ? 0 : -1;
        }
        filter.TextChanged += (_, _) => Fill();
        filter.PreviewKeyDown += (_, e) =>
        {
            int step = e.Key == Key.Down ? 1 : e.Key == Key.Up ? -1 : 0;
            if (step == 0 || list.Items.Count == 0) return;
            list.SelectedIndex = Math.Clamp(list.SelectedIndex + step, 0, list.Items.Count - 1); list.ScrollIntoView(list.SelectedItem); e.Handled = true;
        };
        Fill();
        void Take(MailFolder made)
        {
            folders = All(); filter.Text = ""; Fill(); list.SelectedItem = list.Items.OfType<ListBoxItem>().FirstOrDefault(i => ((MailFolder)i.Tag).Id == made.Id);
            if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem); filter.Focus();
        }
        // A folder that isn't there yet can be made on the way.
        if (make)
        {
            string? why = owner.Desk.Obstacle(Capability.ManageFolders); var said = LabelText("New folder"); said.SetResourceReference(FrameworkElement.MarginProperty, "IconLabelGap");
            var fresh = d.Put(Btn("New folder", Line(Symbol(Icons.Add, "Accent", 14), said), async () => { if (await NewFolder.AskAsync(owner, account, (list.SelectedItem as ListBoxItem)?.Tag as MailFolder, d) is { } made) Take(made); }).Id("Folders.New"), Space.X2);
            fresh.HorizontalAlignment = HorizontalAlignment.Left; fresh.IsEnabled = why == null; if (why != null) { fresh.ToolTip = why; ToolTipService.SetShowOnDisabled(fresh, true); }
        }
        d.Add(title.StartsWith("Copy") ? "Copy" : "Move", 1, () => list.SelectedItem != null, true); d.Add("Cancel", -1);
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem != null) d.DialogResult = true; };
        d.Loaded += (_, _) => filter.Focus();
        return d.ShowDialog() == true ? (list.SelectedItem as ListBoxItem)?.Tag as MailFolder : null;
    }
}

/// <summary>Asks for the name of a new mail folder and for its place, and makes it in the mailbox.</summary>
static class NewFolder
{
#if CHECKS
    /// <summary>Stands in for the window during checks: the name, and whether it goes inside the folder that was offered.</summary>
    internal static Func<string, (string Name, bool Inside)?>? Answer;
#endif
    static string? Problem(Workspace work, string account, string? parent, string text) => string.IsNullOrWhiteSpace(text) ? "Enter a name."
        : work.Mailbox.Folders.Any(f => f.Account == account && (f.ParentId == parent || parent == null && !work.Mailbox.Folders.Any(p => p.Account == account && p.Id == f.ParentId)) && f.Name.Equals(text.Trim(), StringComparison.CurrentCultureIgnoreCase)) ? "There is already a folder with this name here." : null;

    /// <param name="near">The folder the new one is offered to go into. Null offers the top.</param>
    public static async Task<MailFolder?> AskAsync(FrameWindow owner, string account, MailFolder? near, Window? above = null)
    {
        var desk = owner.Desk; var work = desk.Work; string name; string? parent; bool several = work.Mailbox.Accounts.Count > 1;
#if CHECKS
        if (Answer != null) { if (Answer(near?.Name ?? "") is not { } said) return null; name = said.Name; parent = said.Inside ? near?.Id : null; goto Make; }
#endif
        var d = new Dialog(owner, "New folder"); if (above != null) d.Owner = above;
        d.Put(Wrapped("Folder name")); var box = d.Put(new TextBox { Padding = new(Space.X2, 6, Space.X2, 6) }.Named("Folder name").Id("Dialog.Input"), 8);
        d.Put(Wrapped("Where"), Space.X3); var where = d.Put(new ComboBox { MinHeight = Metric.Field, HorizontalAlignment = HorizontalAlignment.Stretch }.Named("Where the folder goes").Id("NewFolder.Where"), 8);
        var error = d.Put(Wrapped("", "Problem", Type.Caption), 6);
        // From the plus in the sidebar any account can take it. Inside a chooser the folder is for the mail that waits.
        foreach (var a in work.Mailbox.Accounts.Where(a => above == null || a.Id == account).OrderByDescending(a => a.Id == account))
        {
            where.Items.Add(new ComboBoxItem { Content = several && above == null ? $"{a.Name}, not inside another folder" : "Not inside another folder", Tag = (a.Id, (string?)null) });
            foreach (var (f, depth) in Folders.Ordered(work.Mailbox.Folders.Where(f => f.Account == a.Id && f.Kind is not (FolderKind.Outbox or FolderKind.Drafts or FolderKind.Sent or FolderKind.Junk or FolderKind.Deleted))))
                where.Items.Add(new ComboBoxItem { Content = new string(Space.Step, depth + 1) + "In " + f.Name, Tag = (a.Id, (string?)f.Id) });
        }
        where.SelectedIndex = 0; if (near != null && where.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (((string, string?))i.Tag).Item2 == near.Id) is { } inside && above == null) where.SelectedItem = inside;
        (string Account, string? Parent) At() => ((string, string?))((ComboBoxItem)where.SelectedItem).Tag;
        d.Add("Create", 1, () => { var p = Problem(work, At().Account, At().Parent, box.Text); error.Text = p ?? ""; return p == null; }, true); d.Add("Cancel", -1);
        d.Loaded += (_, _) => box.Focus();
        if (d.ShowDialog() != true) return null;
        (account, parent) = At(); name = box.Text;
#if CHECKS
    Make:
#endif
        MailFolder? made = null; name = name.Trim();
        await desk.Guard(async () =>
        {
            var told = await work.Provider.CreateFolderAsync(account, parent, name, work.Life); await work.Mailbox.SyncAsync(work.Life);
            made = work.Mailbox.Folders.FirstOrDefault(f => f.Account == account && f.Id == told.Id) ?? told;
        }, "Could not create the folder.");
        return made;
    }
}

public static class Folders
{
    public static string Glyph(FolderKind kind) => kind switch
    {
        FolderKind.Inbox => Icons.Inbox, FolderKind.Sent => Icons.Sent, FolderKind.Drafts => Icons.Edit, FolderKind.Deleted => Icons.Delete, FolderKind.Junk => Icons.Junk,
        FolderKind.Archive => Icons.Archive, FolderKind.Outbox => Icons.Outbox, _ => Icons.Folder
    };
    static int Rank(FolderKind kind) => kind switch { FolderKind.Inbox => 0, FolderKind.Drafts => 1, FolderKind.Sent => 2, FolderKind.Deleted => 3, FolderKind.Archive => 4, FolderKind.Junk => 5, FolderKind.Outbox => 6, _ => 7 };
    /// <summary>Depth-first, default folders in Outlook's order, others by name. A folder whose parent is unknown still appears at the top level.</summary>
    public static IEnumerable<(MailFolder Folder, int Depth)> Ordered(IEnumerable<MailFolder> source)
    {
        var all = source.ToList(); var ids = all.Select(f => f.Id).ToHashSet(); var seen = new HashSet<string>();
        IEnumerable<(MailFolder, int)> Walk(string? parent, int depth)
        {
            foreach (var f in all.Where(f => parent == null ? f.ParentId == null || !ids.Contains(f.ParentId) : f.ParentId == parent).OrderBy(f => Rank(f.Kind)).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (!seen.Add(f.Id)) continue;
                yield return (f, depth);
                foreach (var child in Walk(f.Id, depth + 1)) yield return child;
            }
        }
        return Walk(null, 0);
    }
}

static class DateDialog
{
    public static FollowUp? Ask(FrameWindow owner, string title, FollowUp now)
    {
        var d = new Dialog(owner, title, 380);
        var clock = owner.Desk.Work.Now; var start = (now.Due ?? clock).LocalDateTime;
        // Nine in the morning, or the next hour when that has passed.
        var first = start.Date.AddHours(9) > clock.LocalDateTime ? start.Date.AddHours(9) : clock.LocalDateTime.Date.AddHours(clock.LocalDateTime.Hour + 1);
        d.Put(LabelText("Due", "Sub", 12));
        var due = d.Put(new DatePicker { SelectedDate = start.Date }.Named("Due date"), 4);
        var remind = d.Put(new CheckBox { Content = "Remind me", IsChecked = now.Reminder != null }, 14);
        var time = d.Put(new TextBox { Text = (now.Reminder?.LocalDateTime ?? first).ToString("t"), Padding = new(8, 5, 8, 5), Width = 110, HorizontalAlignment = HorizontalAlignment.Left }.Named("Reminder time"), 6);
        var error = d.Put(Wrapped("", "Problem", 12), 6);
        time.IsEnabled = remind.IsChecked == true; remind.Click += (_, _) => time.IsEnabled = remind.IsChecked == true;
        FollowUp? result = null;
        d.Add("Save", 1, () =>
        {
            if (due.SelectedDate is not { } day) { error.Text = "Choose a date."; return false; }
            DateTimeOffset? reminder = null;
            if (remind.IsChecked == true)
            {
                if (!TimeOnly.TryParse(time.Text, out var at)) { error.Text = "Enter a time such as 9:00."; return false; }
                reminder = new DateTimeOffset(day.Date + at.ToTimeSpan());
                if (reminder <= clock && reminder != now.Reminder) { error.Text = "Choose a time that hasn't passed yet."; return false; }
            }
            result = new(FlagState.Flagged, new DateTimeOffset(day.Date.AddHours(17)), reminder); return true;
        }, true);
        d.Add("Cancel", -1);
        return d.ShowDialog() == true ? result : null;
    }
}
