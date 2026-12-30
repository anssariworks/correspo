using System.Windows.Automation;
using Correspo.Live;
using Correspo.SignIn;

namespace Correspo.Shell;

/// <summary>Preferences > Accounts: every mailbox this PC knows, what the open one can do, and where its copy is kept.</summary>
sealed partial class PreferencesWindow
{
    StackPanel accounts = null!, mailbox = null!;

    PreferenceForm BuildAccounts()
    {
        var form = new PreferenceForm();
        accounts = form.Add(new StackPanel()); form.Finds.Add(new("Your accounts", "Accounts", "add account sign in log in login remove gmail google microsoft 365 outlook.com imap switch mailbox practice", accounts));
        var add = Btn("Add account", "Add account", () => SignInWindow.Open(this)).Tint("Field").Id("Accounts.Add"); add.ToolTip = null; add.HorizontalAlignment = HorizontalAlignment.Left; form.Add(add, Space.X4);

        form.Section("The open mailbox", words: "can cannot abilities send from shared address");
        mailbox = form.Add(new StackPanel());

        form.Section("Where your data is kept", words: "folder files profile location storage drafts index open");
        form.Help("Preferences, drafts, signatures and the copy of your mail are in this folder on this PC.");
        var path = new TextBox { Text = Desk.Profile, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Background = Brushes.Transparent, Padding = new(0), VerticalContentAlignment = VerticalAlignment.Center }.Named("Data folder").Id("Mailbox.Folder");
        path.SetResourceReference(Control.ForegroundProperty, "Ink");
        var open = Btn("Open folder", "Open folder", () => _ = FileManager.ShowAsync(Desk, Desk.Profile)).Tint("Field").Id("Mailbox.OpenFolder"); open.ToolTip = null; open.VerticalAlignment = VerticalAlignment.Center; open.Margin = new(Space.X4, 0, 0, 0);
        open.SetResourceReference(MinHeightProperty, "TextControlThemeMinHeight");
        var row = new DockPanel(); row.DockIn(open, Dock.Right); row.DockIn(path); path.VerticalAlignment = VerticalAlignment.Center; path.Margin = new(-2, 0, 0, 0); form.Add(row);

        BuildKept(form);
        form.Section("Introduction", words: "welcome tour first start help learn");
        form.Help("The three steps you saw when Correspo opened for the first time.");
        var tour = Btn("Show the introduction", "Show the introduction", () => { if (Owner is MainWindow main) { Close(); if (!IsVisible) _ = main.IntroduceAsync(); } }).Tint("Field").Id("Accounts.Tour"); tour.ToolTip = null; tour.HorizontalAlignment = HorizontalAlignment.Left; form.Add(tour, Space.X1);

        form.Section("Default mail app", words: "mailto links windows email program");
        var app = Wrapped("", "Sub"); void Which() => app.Text = MailApp.Now() is { } now ? now.StartsWith("Correspo", StringComparison.Ordinal) ? "Email links open in Correspo." : $"Email links open in {now} now." : "No app opens email links yet.";
        var choose = Btn("Choose in Windows", "Choose in Windows…", () => MailApp.Choose(Desk)).Tint("Field").Id("Accounts.Default"); choose.ToolTip = null; Which();
        form.Setting("Open email links with Correspo", choose, "Windows lets only you decide this. The button puts Correspo on Windows' list and opens the page where you choose it, for email links and for saved emails.", "default mail app mailto eml handler program"); form.Add(app);
        // Outlook may have been opened, or an account added, while this window was in the background.
        Activated += (_, _) => { if (Page == Preferences.Accounts) { ShowList(); Which(); } };
        return form;
    }
    /// <summary>The file that brings everything back on a new PC.</summary>
    void BuildKept(PreferenceForm form)
    {
        form.Section("Your settings in one file", words: "backup back up export import restore new pc computer move transfer copy");
        form.Toggle("Keep a file with my settings", draft.KeepSettings, v => draft.KeepSettings = v, "For a new PC, or the day this one is set up again. Correspo writes your settings, signatures and accounts into the file and keeps it up to date by itself. Passwords and mail are not in it. On the new PC, put it in the folder Correspo in your documents, and Correspo offers to bring everything back.", "backup automatic").Id("Accounts.Keep");
        var place = Wrapped("", "Sub").Id("Accounts.KeptPlace"); string? file = Desk.Kept.Place; bool there = file != null && File.Exists(file);
        place.Timed(() => place.Text = Desk.Kept.Problem is { } wrong ? "The file could not be written the last time. " + wrong : there ? $"{file}\n{(Desk.Pref.KeepSettings ? "Up to date since" : "It isn't kept up to date any more. Last written")} {File.GetLastWriteTime(file!):d MMMM yyyy}, {CalendarTime.Clock(File.GetLastWriteTime(file!))}." : !Desk.Pref.KeepSettings ? "There is no such file on this PC." : Desk.Work is { Own: true } ? "The file is written a moment after you save." : "The file is written once you have added an account.", true); if (Desk.Kept.Problem != null) place.Tint("Problem");
        var show = Btn("Show the file", "Show file", () => _ = FileManager.ShowAsync(Desk, file!)).Tint("Field").Id("Accounts.KeptShow"); show.ToolTip = null; show.IsEnabled = there; show.Margin = new(0, 0, Space.X2, 0);
        var bring = Btn("Bring back from a file", "Bring back from a file…", () => _ = BringAsync()).Tint("Field").Id("Accounts.KeptBring"); bring.ToolTip = null; form.Add(place, Space.X1, Space.X3); form.Add(Line(show, bring), 0, Space.X2); form.Finds.Add(new("Your settings in one file", "Bring back from a file", "import restore backup", bring));
    }
    async Task BringAsync()
    {
        string[] files;
#if CHECKS
        files = Brought is { } b ? [b] :
#else
        files =
#endif
            FilePick.Open(this, "Bring back from a file", "Settings of Correspo (*.json)|*.json", start: Path.GetDirectoryName(Desk.Kept.Place)); if (files.Length == 0) return;
        KeptSettings.Kept kept; try { kept = await KeptSettings.ReadAsync(files[0]); } catch (Exception ex) when (ex is MailException or IOException or UnauthorizedAccessException) { Say(ex.Message, true); return; }
        if (Dialog.Ask(this, "Bring these settings back?", "This file has " + KeptSettings.Describe(kept) + " What you have chosen here until now is replaced. Your accounts and signatures here stay.", "Bring back", "Cancel") != 0) return;
        string? kind = null, left = null; if (!await Desk.Guard(async () => kind = await Desk.Kept.BringAsync(kept), "The settings could not be brought back.")) return;
        var home = main; saved = true; Close(); if (IsVisible) return;
        // Signatures go into the mailbox that is open, and new accounts open it anew.
        if (kind != null && Desk.Holds(kind)) { if (!await Desk.Guard(async () => left = await Desk.Kept.TakeInAsync(Desk.Work), "Your settings are back, but the signatures could not be brought back.")) return; }
        else if (kind != null && home != null) { await home.SwitchAsync(kind); left = Desk.NotTaken; if (!Desk.Holds(kind)) return; }
        Desk.Say("Your settings are back." + (left == null ? "" : " " + left), problem: left != null);
    }
#if CHECKS
    internal static string? Brought;
#endif
    static readonly (Capability Need, string Text)[] abilities =
    [
        (Capability.Read, "Read and search mail"), (Capability.ChangeState, "Mark, flag and categorise"), (Capability.Move, "Move and archive"), (Capability.Delete, "Delete"),
        (Capability.Send, "Send, reply and forward"), (Capability.Recall, "Recall sent messages"), (Capability.Calendar, "Calendar and meetings"), (Capability.Rules, "Rules"),
        (Capability.AutomaticReplies, "Automatic replies"), (Capability.Directory, "Find people and contacts"), (Capability.ManageFolders, "Create, rename and delete folders"), (Capability.SendLater, "Send at a later time")
    ];
    bool switchingHere, menus;

    void ShowAccounts()
    {
        // Choices that wait here for Save were made for the accounts as they were opened before.
        if (Desk.Work?.Kind == Workspace.Together) foreach (var s in new[] { start, draft }) s.Join(Desk.Work.Owners.Select(o => o.Id));
        ShowList(); ShowMailbox();
    }
    /// <summary>The open mailbox wants a new sign-in, or has one again.</summary>
    internal void AccountMoved() { if (built.ContainsKey(Preferences.Accounts) && !switchingHere) ShowList(); }
    void ShowList()
    {
        accounts.Children.Clear();
        var own = Desk.Accounts.All; menus = own.Count > 0;
        if (Desk.Accounts.Damaged) accounts.Children.Add(Wrapped("Correspo can't read its list of accounts. Bring your settings back from a file, or add your account again. Your mail is safe with your mail service, and the unreadable list is kept in your data folder.", "Problem", Type.Body));
        foreach (var a in own)
        {
            string kind = Workspace.KindOf(a.Id); bool here = Desk.Work?.OwnerOf(a.Id) != null;
            bool needs = !Desk.Accounts.Vault.Has(a.Id) || here && Desk.Work!.Provider.ConnectionOf(a.Id) == Connection.SignInRequired;
            var more = IconButton("More for " + a.Address, Icons.More, () => { }).Id("Accounts.More." + a.Id);
            more.Click += (_, _) => Pop(more, [Option("Sign in again…", () => SignInWindow.Open(this, a)), Option("Remove from this PC…", () => _ = RemoveAsync(a)).Red()]);
            var act = needs ? Btn("Sign in again", "Sign in again", () => SignInWindow.Open(this, a), "Primary").Id("Accounts.Again." + a.Id) : here ? null : Btn("Open " + a.Address, "Open", () => _ = OpenAsync(kind)).Tint("Field").Id("Accounts.Open." + a.Id);
            accounts.Children.Add(Row(Marks.Of(KnownServices.Of(a)) ?? Symbol(Icons.Mail, "Sub", 20), a.Address, needs ? "Sign in needed. The mail that is already here can still be read." : here ? "Open now" : a.Name, act, more, needs));
        }
        bool practice = Desk.Work?.Kind == Workspace.Practice, outlook = Desk.Work?.Kind == Workspace.Outlook;
        accounts.Children.Add(Row(Symbol(Icons.Play, "Sub", 20), "Practice mailbox", practice ? "Open now. Nothing sent here reaches a real person." : "Made-up mail for trying everything. Nothing leaves this PC.", practice ? null : Btn("Open the practice mailbox", "Open", () => _ = OpenAsync(Workspace.Practice)).Tint("Field").Id("Accounts.Open.Practice"), null, false));
        var words = Wrapped("", "Sub", Type.Secondary).Id("Mailbox.Outlook");
        accounts.Children.Add(Row(Symbol(Icons.Read, "Sub", 20), "Classic Outlook on this PC, read-only", words, outlook ? null : Btn("Open Outlook, read-only", "Open", () => _ = OpenAsync(Workspace.Outlook)).Tint("Field").Id("Accounts.Open.Outlook"), null));
        if (outlook) words.Text = "Open now. Correspo changes nothing in it."; else _ = CheckAsync();
        async Task CheckAsync()
        {
            words.Text = "Checking…";
            try { words.Text = (await Task.Run(OutlookProvider.Check)).Message; }
            catch (Exception ex) { Desk.Record(ex); words.Text = "Correspo could not tell whether classic Outlook is installed."; }
        }
    }
    FrameworkElement Row(FrameworkElement mark, string title, string state, Button? act, Button? more, bool warn) => Row(mark, title, Wrapped(state, warn ? "Warn" : "Sub", Type.Secondary), act, more);
    FrameworkElement Row(FrameworkElement mark, string title, TextBlock state, Button? act, Button? more)
    {
        mark.Width = Space.X6; mark.VerticalAlignment = VerticalAlignment.Center; if (mark is TextBlock t) t.TextAlignment = TextAlignment.Center;
        var words = new StackPanel { Margin = new(Space.X4, 0, Space.X4, 0), VerticalAlignment = VerticalAlignment.Center }; words.Children.Add(Wrapped(title, "Ink", Type.Body)); words.Children.Add(state);
        // Beside rows with a menu its place is kept in the others, so the buttons stand in one line.
        var side = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; if (act != null) { act.ToolTip = null; act.VerticalAlignment = VerticalAlignment.Center; side.Children.Add(act); }
        if (more != null) { more.Margin = new(Space.X1, 0, 0, 0); side.Children.Add(more); } else if (menus) side.Children.Add(new Border { Width = Metric.IconButton + Space.X1 });
        var row = new DockPanel { MinHeight = Metric.RowTwo, Margin = new(0, 0, 0, Space.X2) }; row.DockIn(mark); row.DockIn(side, Dock.Right); row.DockIn(words); return row;
    }

    Workspace? described; string? shownOwner;
    /// <param name="afresh">The same mailbox, with something about it changed. Otherwise what is typed here stays.</param>
    void ShowMailbox(bool afresh = false)
    {
        if (!afresh && described != null && ReferenceEquals(described, Desk.Work)) return;
        described = Desk.Work; mailbox.Children.Clear();
        void Put(FrameworkElement e, double top = 0) { e.Margin = new(e.Margin.Left, top, e.Margin.Right, 0); mailbox.Children.Add(e); }
        if (!Desk.Connected) { Put(Wrapped("The mailbox is still opening.", "Ink", Type.Body)); return; }
        // With several accounts it says what each of them can do, because their services differ.
        var owners = Desk.Work.Owners; var owner = owners.FirstOrDefault(o => o.Id == shownOwner) ?? owners.FirstOrDefault(o => o.Id == Main?.Viewed) ?? owners.FirstOrDefault(); shownOwner = owner?.Id;
        var info = owner != null ? Desk.Work.Provider.InfoOf(owner.Id) : Desk.Work.Provider.Info;
        if (owners.Count < 2) Put(LabelText(Desk.Work.Title, "Ink", Type.Body, true).Id("Mailbox.Name"));
        else
        {
            var pick = new ComboBox { MinWidth = 280, HorizontalAlignment = HorizontalAlignment.Left }.Named("Account to describe").Id("Mailbox.Name");
            foreach (var o in owners) pick.Items.Add(new ComboBoxItem { Content = o.Address, Tag = o.Id, IsSelected = o.Id == shownOwner }.Named(o.Address));
            pick.SelectionChanged += (_, _) => { if (pick.SelectedItem is ComboBoxItem { Tag: string id } && id != shownOwner) { shownOwner = id; ShowMailbox(true); mailbox.Children.OfType<ComboBox>().FirstOrDefault()?.Focus(); } }; Put(pick);
        }
        if ((info.Limitation ?? (owner != null ? null : info.Live ? "Correspo reads this mailbox and changes nothing in it." : "A fictional mail service on this PC. Nothing sent here reaches a real person.")) is { } about) Put(Wrapped(about), Space.X1);
        if (owner == null) foreach (var (a, i) in Desk.Work.Mailbox.Accounts.Select((a, i) => (a, i))) Put(Wrapped(a.Part ? a.Name : a.Address.Address + (a.Shared ? "  (shared)" : ""), "Ink", Type.Body), i == 0 ? Space.X3 : Space.X1);
        void Group(string title, bool can)
        {
            var some = abilities.Where(a => info.Can(a.Need) == can).ToList(); if (some.Count == 0) return;
            Put(LabelText(title, "Sub", Type.Caption), Space.X4);
            var wrap = new WrapPanel().Id(can ? "Mailbox.Can" : "Mailbox.Cannot");
            foreach (var (_, text) in some)
            {
                var icon = Symbol(can ? Icons.Tick : Icons.Close, can ? "ArchiveGreen" : "Sub", can ? 13 : 11); icon.Width = Space.X6;
                var item = Line(icon, LabelText(text)); item.Width = 264; item.MinHeight = Space.X8; wrap.Children.Add(item);
            }
            Put(wrap, Space.X1);
        }
        Group("Correspo can", true); Group("Correspo can't", false);
        if (abilities.FirstOrDefault(a => !info.Can(a.Need)) is { Text: not null } missing && !info.Live && Desk.Obstacle(missing.Need, owner?.Id) is { } why && why != info.Limitation) Put(Wrapped(why), Space.X2);
        if (owner != null) ShowSenders(Desk.Accounts.Find(owner.Id) ?? owner, Put);
    }

    /// <summary>Shared addresses, such as an office mailbox. The person says which they may use. The mail service decides, and refuses the message if they may not.</summary>
    void ShowSenders(MailAccount account, Action<FrameworkElement, double> put)
    {
        put(LabelText("Also send from", "Ink", Type.Body), Space.X5);
        put(Wrapped(account.Service == MailService.Google ? "For a second address of yours. Add it in Gmail's own settings first, under Accounts, and confirm it there. Gmail sends from your main address in place of one it doesn't know, and says nothing." : "For a shared address, such as an office mailbox. Your mail administrator has to allow it first."), 2);
        foreach (var a in account.Also)
        {
            var away = IconButton("Remove " + a.Address, Icons.Close, () => Keep(account with { Also = [.. account.Also.Where(o => o != a)] })).Id("Accounts.Unsend." + a.Address);
            var row = new DockPanel(); row.DockIn(away, Dock.Right); var text = Wrapped(a.Name.Length > 0 ? $"{a.Name}  {a.Address}" : a.Address, "Ink", Type.Body); text.VerticalAlignment = VerticalAlignment.Center; row.DockIn(text); put(row, Space.X1);
        }
        var name = new TextBox { MinWidth = 150 }.Named("Name people see").Id("Accounts.SendName"); var address = new TextBox { MinWidth = 220, Margin = new(Space.X2, 0, Space.X2, 0) }.Named("Shared address").Id("Accounts.SendAddress");
        var wrong = Wrapped("", "Problem", Type.Secondary); wrong.Show(false); AutomationProperties.SetLiveSetting(wrong, AutomationLiveSetting.Assertive);
        var add = Btn("Add this address", "Add", () =>
        {
            string at = address.Text.Trim();
            string? why = !MimeKit.MailboxAddress.TryParse(at, out var parsed) || parsed.Address != at || !at.Contains('@') ? "Enter a whole email address." : at.Equals(account.Address, StringComparison.OrdinalIgnoreCase) || account.Also.Any(o => o.Address.Equals(at, StringComparison.OrdinalIgnoreCase)) ? "That address is already here." : null;
            if (why != null) { wrong.Text = why; wrong.Show(true); address.Focus(); return; }
            Keep(account with { Also = [.. account.Also, new MailAddress(name.Text.Trim(), at)] });
        }).Tint("Field").Id("Accounts.SendAdd"); add.ToolTip = null;
        var line = new Grid(); line.ColumnDefinitions.Add(new() { Width = new(2, GridUnitType.Star) }); line.ColumnDefinitions.Add(new() { Width = new(3, GridUnitType.Star) }); line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        // Each field says what goes into it above it, so nothing disappears when somebody types.
        line.RowDefinitions.Add(new() { Height = GridLength.Auto }); line.RowDefinitions.Add(new() { Height = GridLength.Auto }); var one = LabelText("Name people see", "Sub", Type.Caption); var two = LabelText("Address", "Sub", Type.Caption); two.Margin = new(Space.X2, 0, 0, 0);
        line.Children.Add(one); line.Children.Add(two.At(0, 1)); line.Children.Add(name.At(1, 0)); line.Children.Add(address.At(1, 1)); line.Children.Add(add.At(1, 2)); name.Margin = new(0, Space.X1, 0, 0); address.Margin = new(Space.X2, Space.X1, Space.X2, 0); add.Margin = new(0, Space.X1, 0, 0);
        put(line, Space.X3); put(wrong, Space.X1);

        void Keep(MailAccount next)
        {
            try { Desk.Accounts.Save(next); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MailException) { Say(Desk.Explain(ex), true); return; }
            if (Desk.Work?.OwnerOf(next.Id) != null) _ = Desk.Guard(() => Desk.Work.ChangeAsync(next), "Could not check for mail.");
            ShowMailbox(true);
        }
    }
    MainWindow? Main => Owner as MainWindow ?? Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(m => m.Desk == Desk);
    async Task OpenAsync(string kind)
    {
        if (switchingHere || Main is not { } window) return;
        switchingHere = true; try { await window.SwitchAsync(kind); } finally { switchingHere = false; }
        ShowAccounts();
    }
    internal async Task RemoveAsync(MailAccount a)
    {
        if (switchingHere || Main is not { } window) return;
        if (Dialog.Warn(this, $"Remove {a.Address} from this PC?", "The copy of its mail on this PC is deleted, and so are the drafts written here. A draft that isn't in the mailbox yet is lost. The mailbox itself stays as it is, and you can add the account again." + (Desk.Accounts.All.Count == 1 && Desk.Kept.Place is { } file && File.Exists(file) ? " The file with your settings in your documents keeps the address and your signatures, so that you can bring them back. Delete that file if you don't want this." : ""), "Remove", "Cancel") != 0) return;
        switchingHere = true;
        try
        {
            Task Go() => Together.RemoveAsync(Desk.Accounts, a.Id, Desk.Clock);
            // Its files are in use while it is open.
            if (Desk.Work?.OwnerOf(a.Id) == null) await Task.Run(Go);
            else if (!window.Reconsider()) await Desk.SwitchAsync(Desk.Accounts.All.Count > 1 ? Workspace.Together : Workspace.Practice, Go);
            if (Desk.Accounts.Find(a.Id) != null) { Say($"{a.Address} is still open, so it wasn't removed.", true); return; }
            foreach (var s in new[] { Desk.Pref, start, draft }) s.ForgetAccount(a.Id); Desk.SavePreferences(); Desk.Saved.Forget(a.Id); _ = Desk.Places.ForgetAsync(a.Id); Say($"{a.Address} was removed from this PC.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Desk.Record(ex); Say("The account is signed out, but some of its files are in use and stay in your data folder. Remove them after you restart Correspo.", true); }
        catch (MailException ex) { Say(ex.Message, true); }
        finally { switchingHere = false; ShowAccounts(); }
    }
}
