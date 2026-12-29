using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Correspo.Controlled;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Every account signs as itself, and folders can be put right, removed and emptied.</summary>
sealed class SignatureAndFolderChecks : IChecks
{
    public string Area => "Folders and own signatures";
    public int Minimum => 48;
    public int Order => 20;

    internal static MenuItem Item(IEnumerable<Control> menu, string name) => menu.OfType<MenuItem>().First(i => i.Header as string == name);
    internal static string Names(IEnumerable<Control> menu) => string.Join("|", menu.OfType<MenuItem>().Select(i => i.Header));
    /// <summary>Starts something that asks in a dialog, and returns that dialog while it is open.</summary>
    internal static async Task<Dialog> DialogAsync(Action start)
    {
        _ = Application.Current.Dispatcher.BeginInvoke(start); Dialog? d = null;
        await World.UntilAsync(() => (d = Application.Current.Windows.OfType<Dialog>().FirstOrDefault(x => x.IsLoaded)) != null, "the dialog"); await World.SettleAsync(60); return d!;
    }
    static async Task FromAsync(ComposeView c, string account)
    {
        World.Click(c.FromMenu().OfType<MenuItem>().First(i => ((string)i.Header).Contains(account, StringComparison.Ordinal))); await World.SettleAsync(500);
    }

    public async Task RunAsync(Suite suite)
    {
        await SignaturesAsync(suite); await MigrationAsync(suite); await FoldersAsync(suite); await ReadOnlyAsync(suite);
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    static async Task SignaturesAsync(Suite suite)
    {
        string profile; SignatureDefaults sam, other;
        await using (var w = await World.OpenAsync(suite, "own", prefs: p => { p.Theme = "Light"; p.HoldSeconds = 5; }))
        {
            profile = w.Profile; var main = w.Main; var desk = w.Desk; await w.IndexedAsync(); await desk.SettleSignaturesAsync(desk.Work);
            sam = desk.Pref.SignedBy("practice", Mail.Sam); other = desk.Pref.SignedBy("practice", Mail.Freelance);
            suite.Check(sam.New != null && other.New != null && sam.New != other.New && desk.Pref.SignedBy("practice", Mail.Reports) == new SignatureDefaults(), "each practice account starts with a signature of its own, and the shared mailbox with none");
            async Task<ComposeView> New(string account, ComposeMode mode = ComposeMode.New, MessageRow? source = null) { var old = main.Compose; await desk.ComposeAsync(main, mode, source, account); return await main.ComposedAsync(old); }
            async Task<string> Held(ComposeView c) { string h = await c.Editor.HtmlAsync(); return $"{h.Count("data-signature")} {(h.Contains("Haddad Editing", StringComparison.Ordinal) || !h.Contains("Northline", StringComparison.Ordinal) ? "own" : "Northline")}"; }

            var c = await New(Mail.Freelance); suite.Equal("1 own", await Held(c), "a message from the second account carries its own signature, not the first one's");
            var letter = w.Service.Inspect(Mail.Freelance).First(i => i.Folder.Kind == FolderKind.Inbox); c = await New(Mail.Freelance, ComposeMode.Reply, await w.RowAsync(letter.Key));
            string mine = await c.Editor.EvalAsync("document.querySelector('[data-signature]').innerText"); suite.Check(mine.Length > 0 && !mine.Contains("Northline", StringComparison.Ordinal), "and so does a reply there", mine);

            // Another sender brings another signature, once.
            var shared = w.Desk.Work.AccountOf(Mail.Sam)!.Identities.First(i => i.SharedMailbox == Mail.Reports); { var old = main.Compose; await desk.ComposeAsync(main, ComposeMode.New, null, Mail.Sam, shared); c = await main.ComposedAsync(old); }
            suite.Check(c.Draft!.From.Address == Mail.Reports && c.Draft.SignatureId == null, "a message started for the shared mailbox carries no personal signature");
            c = await New(Mail.Sam); suite.Equal("1 Northline", await Held(c), "the first account signs as before");
            c.SubjectBox.Text = "Kept subject"; await c.Editor.TypeAsync("Words written first.");
            await FromAsync(c, Mail.Freelance); string html = await c.Editor.HtmlAsync();
            suite.Equal("1 own", await Held(c), "changing From swaps the signature exactly once");
            suite.Check(html.Contains("Words written first.", StringComparison.Ordinal) && c.SubjectBox.Text == "Kept subject" && c.Draft != null, "and touches nothing else that was written");
            await c.SaveAsync(); suite.Check(c.Draft!.SignatureId == other.New && c.Draft.Account == Mail.Freelance, "the saved draft knows it");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, "signature-second-account-light.png"));
            await FromAsync(c, Mail.Reports); suite.Equal("own 0", $"{(await Held(c)).Split(' ')[1]} {await c.Editor.EvalAsync("(document.querySelector('[data-signature]')?.innerText ?? '').trim().length")}", "a mailbox without one signs with nothing");
            await FromAsync(c, Mail.Sam); suite.Equal("1 Northline", await Held(c), "going back brings the first one back once");
            suite.Equal("2", await c.Editor.EvalAsync("[...document.querySelectorAll('[data-signature] img')].filter(i => i.naturalWidth > 0).length"), "with its pictures");

            // What the user chose or changed stays.
            var all = await desk.Work.Drafts.SignaturesAsync(default);
            await c.SignAsync(all.Single(s => s.Id == other.New)); await FromAsync(c, Mail.Reports); suite.Check(c.Draft != null && (await Held(c)).StartsWith("1 own", StringComparison.Ordinal) && (await c.Editor.EvalAsync("document.querySelector('[data-signature]').innerText.trim().length")) != "0", "a signature picked by hand stays when From changes");
            c = await New(Mail.Sam); await c.Editor.EvalAsync("(() => { const r = document.createRange(); r.selectNodeContents(document.querySelector('[data-signature]')); r.collapse(false); getSelection().removeAllRanges(); getSelection().addRange(r); document.execCommand('insertText', false, ' Only this week'); })()"); await World.SettleAsync(200);
            await FromAsync(c, Mail.Freelance); html = await c.Editor.HtmlAsync(); suite.Check(html.Contains("Only this week", StringComparison.Ordinal) && html.Contains("Northline", StringComparison.Ordinal), "a signature edited in the message stays too");

            // Defaults are set per account.
            var p = await w.OpenPreferencesAsync("Signatures"); await World.UntilAsync(() => p.Signatures!.Editor.Ready, "the editor", 20);
            PreferencesDriver.Choose(p, "Signatures.Account", Mail.Reports); await World.SettleAsync(120);
            suite.Equal("No signature", (string)((ComboBoxItem)p.Signatures!.ForNew.SelectedItem).Content, "Preferences shows the choice of the account selected there");
            PreferencesDriver.Choose(p, "Signatures.New", "Haddad Editing"); await World.SettleAsync(200); await World.ShotAsync(p, Path.Combine(suite.Evidence, "signature-defaults-light.png"));
            suite.Equal("", string.Join(" ", PreferencesDriver.Clipped(p)), "nothing is cut off there"); await p.CloseAsync("Save");
            suite.Check(desk.Pref.SignedBy("practice", Mail.Reports).New == other.New && desk.Pref.SignedBy("practice", Mail.Sam) == sam && desk.Pref.SignedBy("practice", Mail.Freelance) == other, "and saves it for that account only");

            // A second mailbox in the same profile has its own signatures and its own defaults.
            var first = desk.Work; string root = suite.Folder("own-second"); var service = await Task.Run(() => PracticeWorld.CreateAsync(Path.Combine(root, "service"), w.Clock));
            var second = await Task.Run(() => Workspace.OpenAsync(root, "second", service, service.Connect(), w.Clock, default)); desk.Attach(second);
            await World.UntilAsync(() => second.Mailbox.Accounts.Count > 1 && second.Mailbox.Status.LastSync != null, "the second mailbox", 30);
            await second.Drafts.SaveSignatureAsync(new("theirs", "Second", "<p>Second mailbox signature</p>", []), default);
            p = await w.OpenPreferencesAsync("Signatures"); await World.UntilAsync(() => p.Signatures!.Editor.Ready, "the editor", 20);
            PreferencesDriver.Choose(p, "Signatures.New", "Second"); PreferencesDriver.Choose(p, "Signatures.Reply", "Second"); await p.CloseAsync("Save");
            desk.Attach(first); await World.SettleAsync(300);
            suite.Check(desk.Pref.SignedBy("practice", Mail.Sam) == sam && desk.Pref.SignedBy("second", Mail.Sam) == new SignatureDefaults("theirs", "theirs"), "a default set in one mailbox leaves the other's alone");
            c = await New(Mail.Sam); suite.Equal("1 Northline", await Held(c), "and messages there still carry their signature");
            await second.DisposeAsync();
        }
        await using (var w = await World.OpenAsync(suite, "own", profile, p => p.Theme = "Dark"))
        {
            suite.Check(w.Desk.Pref.SignedBy("practice", Mail.Sam) == sam && w.Desk.Pref.SignedBy("practice", Mail.Reports).New == other.New && w.Desk.Pref.SignedBy("second", Mail.Sam).New == "theirs", "all of it survives a restart");
        }
    }

    static async Task MigrationAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "older"); var desk = w.Desk; var store = desk.Work.Drafts;
        await desk.SettleSignaturesAsync(desk.Work); string brand = desk.Pref.SignedBy("practice", Mail.Sam).New!; await store.SaveSignatureAsync(new("mine", "Mine", "<p>Mine</p>", []), default);
        desk.Pref.Signatures.Clear(); desk.Pref.NewSignature = brand; desk.Pref.ReplySignature = "mine"; await desk.SettleSignaturesAsync(desk.Work);
        suite.Equal(new SignatureDefaults(brand, "mine"), desk.Pref.SignedBy("practice", Mail.Sam), "an older profile keeps its choices for the first account");
        suite.Equal(new SignatureDefaults(null, "mine"), desk.Pref.SignedBy("practice", Mail.Freelance), "the employer's signature isn't spread to the other accounts, one's own is");
        suite.Check(desk.Pref.NewSignature == null && desk.Pref.ReplySignature == null, "and the old values are used up");
        desk.Pref.Signatures.Clear(); desk.Pref.NewSignature = "from-another-mailbox"; await desk.SettleSignaturesAsync(desk.Work);
        suite.Check(desk.Pref.NewSignature == "from-another-mailbox" && desk.Pref.SignedBy("practice", Mail.Sam).New == null, "a choice that belongs to another mailbox waits for that one");
    }

    static async Task FoldersAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "folders", prefs: p => { p.Theme = "Light"; p.FoldersOpen = true; }); var main = w.Main; var desk = w.Desk; var work = desk.Work; await w.IndexedAsync();
        MailFolder Get(string account, FolderKind kind) => work.Folder(account, kind)!;
        MailFolder? Named(string name) => work.Mailbox.Folders.FirstOrDefault(f => f.Account == Mail.Sam && f.Name == name);
        async Task<MessageRow> Row(MessageKey key) => await w.RowAsync(key);
        FolderKind Where(MessageKey key) => w.Service.Inspect(key.Account).Single(i => i.Key == key).Folder.Kind;

        // ---- Rename ----
        await work.Provider.CreateFolderAsync(Mail.Sam, null, "Prooofs", default); await work.Mailbox.SyncAsync(default); var folder = Named("Prooofs")!;
        await work.Provider.CreateFolderAsync(Mail.Sam, folder.Id, "Old rounds", default); await work.Mailbox.SyncAsync(default); var child = Named("Old rounds")!;
        suite.Equal(0, work.Mailbox.Folders.Where(f => f.Kind != FolderKind.Other).Count(f => Names(main.FolderMenu(f)) is var n && (n.Contains("Rename", StringComparison.Ordinal) || n.Contains("Delete…", StringComparison.Ordinal))), "Inbox and the other standard folders offer neither Rename nor Delete");
        suite.Equal("", string.Join(" ", work.Mailbox.Folders.Where(f => Names(main.FolderMenu(f)).Contains("Empty", StringComparison.Ordinal) != (f.Kind is FolderKind.Deleted or FolderKind.Junk)).Select(f => f.Name)), "only Deleted Items and Junk Email offer Empty");
        await main.NavigateAsync(new Place(ListScope.Folder(Mail.Sam, folder.Id))); await World.SettleAsync(150);
        var d = await DialogAsync(() => World.Click(Item(main.FolderMenu(folder), "Rename…"))); var input = World.ById<TextBox>(d, "Dialog.Input"); suite.Equal("Prooofs", input.Text, "Rename starts from the present name");
        input.Text = " "; World.Click(World.ById<Button>(d, "Dialog.Rename")); suite.Check(d.IsVisible && World.All<TextBlock>(d).Any(t => t.Text == "Enter a name."), "an empty name is refused in place");
        await World.ShotAsync(d, Path.Combine(suite.Evidence, "folder-rename-light.png"));
        input.Text = "Proofs"; World.Click(World.ById<Button>(d, "Dialog.Rename")); await World.UntilAsync(() => Named("Proofs") != null, "the new name"); await World.SettleAsync(200);
        suite.Check(Named("Proofs")!.Id == folder.Id && Named("Prooofs") == null && Named("Old rounds")!.ParentId == folder.Id && main.ListTitle.Contains("Proofs", StringComparison.Ordinal), "the same folder has the new name everywhere", main.ListTitle);

        // ---- Delete, and take it back ----
        folder = Named("Proofs")!; var letters = w.Service.Inspect(Mail.Sam).Where(i => i.Folder.Kind == FolderKind.Inbox).Take(3).ToList(); var bytes = letters.Select(l => Mail.Hash(l.Mime)).ToList();
        await desk.MoveAsync([await Row(letters[0].Key), await Row(letters[1].Key)], folder); await desk.MoveAsync([await Row(letters[2].Key)], child);
        var rules = (IMailRules)work.Provider; var rule = await rules.SaveRuleAsync(Mail.Sam, new("", "File proofs", true, 9, new(From: "nobody@nowhere.example"), null, new(MoveTo: child.Id)), default);
        desk.Pref.Favourites["practice"] = [Mail.Sam + "|" + folder.Id]; await work.Mailbox.SyncAsync(default);
        await main.NavigateAsync(new Place(ListScope.Folder(Mail.Sam, folder.Id))); int answer = -1; Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answer;
        try
        {
            World.Click(Item(main.FolderMenu(folder), "Delete…")); await World.UntilAsync(() => Dialog.Asked.Count == 1, "the question"); await World.SettleAsync(200);
            suite.Check(Dialog.Asked[0].Contains("“Proofs” and its 1 subfolder", StringComparison.Ordinal) && Dialog.Asked[0].Contains("3 messages will move to Deleted Items", StringComparison.Ordinal) && Dialog.Asked[0].Contains("1 rule that files mail there will be switched off", StringComparison.Ordinal), "Delete says what will happen to the folder, its messages and its rules", Dialog.Asked[0]);
            suite.Check(Named("Proofs") != null && letters.All(l => Where(l.Key) == FolderKind.Other), "and Cancel changes nothing");
            answer = 0; World.Click(Item(main.FolderMenu(folder), "Delete…")); await World.UntilAsync(() => Named("Proofs") == null && main.Place.Scope.Kind == ScopeKind.Latest, "the deletion"); await World.SettleAsync(300);
            suite.Check(Named("Old rounds") == null && letters.All(l => Where(l.Key) == FolderKind.Deleted), "the folder and its subfolder are gone and their messages are in Deleted Items");
            suite.Check(!(await rules.RulesAsync(Mail.Sam, default)).Single(r => r.Id == rule.Id).Enabled && desk.Pref.Favourites["practice"].Count == 0, "the rule is off and Quick access lets go of it");
            await desk.UndoAsync(); await World.UntilAsync(() => Named("Old rounds") != null, "the folders to return"); await World.SettleAsync(300); var back = Named("Proofs")!; var old = Named("Old rounds")!;
            string At(MessageKey k) => w.Service.Inspect(Mail.Sam).Single(i => i.Key == k).Folder.Id;
            suite.Check(old.ParentId == back.Id && At(letters[0].Key) == back.Id && At(letters[1].Key) == back.Id && At(letters[2].Key) == old.Id && letters.Select(l => Mail.Hash(w.Service.Inspect(Mail.Sam).Single(i => i.Key == l.Key).Mime)).SequenceEqual(bytes), "Undo rebuilds both folders with every message in its place");
            suite.Check((await rules.RulesAsync(Mail.Sam, default)).Single(r => r.Id == rule.Id) is { Enabled: true } on && on.Then.MoveTo == old.Id && desk.Pref.Favourites["practice"].Single() == Mail.Sam + "|" + back.Id, "and connects its rule and Quick access again");

            // ---- Junk, both ways ----
            var stray = await Row(w.Service.Inspect(Mail.Sam).First(i => i.Folder.Kind == FolderKind.Inbox).Key); suite.Check(Names(Commands.Menu(main, [stray])).Contains("Mark as junk", StringComparison.Ordinal), "mail in the Inbox can be marked as junk");
            World.Click(Item(Commands.Menu(main, [stray]), "Mark as junk")); await World.UntilAsync(() => Where(stray.Key) == FolderKind.Junk, "the move to junk"); await World.SettleAsync(200); stray = await Row(stray.Key);
            suite.Check(Names(Commands.Menu(main, [stray])) is var names && names.Contains("Not junk", StringComparison.Ordinal) && !names.Contains("Mark as junk", StringComparison.Ordinal), "in Junk Email the menu offers Not junk instead");
            World.Click(Item(Commands.Menu(main, [stray]), "Not junk")); await World.UntilAsync(() => Where(stray.Key) == FolderKind.Inbox, "the rescue"); await World.SettleAsync(150); suite.Check(main.StatusText.StartsWith("Moved to Inbox", StringComparison.Ordinal), "which brings the message back to the Inbox", main.StatusText);
            await desk.MoveAsync([await Row(stray.Key)], Get(Mail.Sam, FolderKind.Inbox)); suite.Check(main.StatusText.Contains("already there", StringComparison.Ordinal), "a move that has nothing to do says so", main.StatusText);

            // ---- Empty ----
            foreach (var account in new[] { Mail.Sam, Mail.Freelance }) foreach (var i in w.Service.Inspect(account).Where(i => i.Folder.Kind == FolderKind.Inbox).Take(2).ToList()) await desk.MoveAsync([await Row(i.Key)], Get(account, FolderKind.Junk));
            await work.Mailbox.SyncAsync(default); int Junk(string a) => w.Service.Inspect(a).Count(i => i.Folder.Kind == FolderKind.Junk); int Total() => w.Service.Inspect(Mail.Sam).Count;
            int junk = Junk(Mail.Sam), others = Junk(Mail.Freelance), total = Total(); answer = -1; Dialog.Asked.Clear();
            World.Click(Item(main.FolderMenu(Get(Mail.Sam, FolderKind.Junk)), $"Empty {Get(Mail.Sam, FolderKind.Junk).Name}…")); await World.UntilAsync(() => Dialog.Asked.Count == 1, "the question"); await World.SettleAsync(200);
            suite.Check(Dialog.Asked[0].Contains($"{junk} messages", StringComparison.Ordinal) && Dialog.Asked[0].Contains(Mail.Sam, StringComparison.Ordinal) && Dialog.Asked[0].Contains("deleted permanently. This can't be undone.", StringComparison.Ordinal), "Empty says how many, whose, and that it is final", Dialog.Asked[0]);
            suite.Equal(junk, Junk(Mail.Sam), "Cancel keeps them all");
            answer = 0; World.Click(Item(main.FolderMenu(Get(Mail.Sam, FolderKind.Junk)), $"Empty {Get(Mail.Sam, FolderKind.Junk).Name}…")); await World.UntilAsync(() => Junk(Mail.Sam) == 0, "the emptying"); await World.SettleAsync(200);
            suite.Equal($"{total - junk} {others}", $"{Total()} {Junk(Mail.Freelance)}", "exactly that folder is emptied, not the one of the other account");
            suite.Check(!Item(main.FolderMenu(Get(Mail.Sam, FolderKind.Junk)), $"Empty {Get(Mail.Sam, FolderKind.Junk).Name}…").IsEnabled, "an empty folder can't be emptied again");
        }
        finally { Dialog.Answer = null; }

        // ---- Small promises ----
        var task = await Row(w.Service.Inspect(Mail.Sam).First(i => i.Folder.Kind == FolderKind.Inbox).Key); await Commands.RunAsync(main, MailCommand.ToggleFlag, [task]); task = await Row(task.Key); string one = $"{task.Header.Flag.State} {task.Header.Flag.Due?.ToLocalTime().Date == work.Now.LocalDateTime.Date}";
        await Commands.RunAsync(main, MailCommand.ToggleFlag, [task]); task = await Row(task.Key);
        suite.Equal("Flagged True Complete", $"{one} {task.Header.Flag.State}", "Insert flags for today, then marks complete, as in Outlook");
        suite.Equal("Flag for today, or mark complete", KeyList.All.SelectMany(g => g.Keys).Single(k => k.Command == MailCommand.ToggleFlag).Text, "and the list of shortcuts says so");
        var subject = World.All<SubjectRowView>(main).FirstOrDefault(r => r.DataContext is SubjectItem { Folder.Unread: > 0 });
        suite.Check(subject != null && World.All<TextBlock>(subject).Single(t => t.Text == ((SubjectItem)subject.DataContext).Folder.Count.ToString("N0")).FontWeight == FontWeights.Normal, "a subject's total stays quiet, so it doesn't read as the number of unread messages");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "folders-light.png"));
    }

    static async Task ReadOnlyAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "folders-readonly", wrap: p => ServiceSigns.Around(p, true)); var folders = w.Desk.Work.Mailbox.Folders;
        await World.UntilAsync(() => w.Desk.Work.Mailbox.Folders.Any(f => f.Kind == FolderKind.Other), "the folders", 30); folders = w.Desk.Work.Mailbox.Folders;
        var items = new[] { Item(w.Main.FolderMenu(folders.First(f => f.Kind == FolderKind.Other)), "Rename…"), Item(w.Main.FolderMenu(folders.First(f => f.Kind == FolderKind.Other)), "Delete…"), w.Main.FolderMenu(folders.First(f => f.Kind == FolderKind.Deleted)).OfType<MenuItem>().Last() };
        suite.Check(items.All(i => !i.IsEnabled && (i.ToolTip as string ?? "").Contains("read-only", StringComparison.Ordinal)), "a read-only mailbox offers none of this and says why", string.Join("|", items.Select(i => i.ToolTip)));
        int before = w.Service.Inspect(Mail.Sam).Count; await w.Desk.EmptyAsync(w.Main, folders.First(f => f.Kind == FolderKind.Deleted)); await w.Desk.DeleteFolderAsync(w.Main, folders.First(f => f.Kind == FolderKind.Other));
        suite.Check(w.Service.Inspect(Mail.Sam).Count == before && w.Main.StatusText.Contains("read-only", StringComparison.Ordinal), "and refuses it from anywhere else", w.Main.StatusText);
    }
}

/// <summary>What Correspo says by itself: a follow-up that is due, and mail that arrives while the user works elsewhere.</summary>
sealed class ReminderAndNoticeChecks : IChecks
{
    public string Area => "Reminders and new mail";
    public int Minimum => 32;
    public int Order => 21;

    public async Task RunAsync(Suite suite)
    {
        try { await NoticesAsync(suite); await FollowUpsAsync(suite); }
        finally { MailNotice.State = null; CalendarReminders.Automatic = false; }
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    static async Task NoticesAsync(Suite suite)
    {
        int state = 5; MailNotice.State = () => state;
        await using var w = await World.OpenAsync(suite, "notice", prefs: p => { p.Theme = "Light"; p.Notifications = true; }); var main = w.Main; await w.IndexedAsync(); MailNotice? Now() => MailNotice.Current(w.Desk);
        suite.Check(Now() == null, "opening a full mailbox announces nothing");
        // The window under test isn't the one in use, as when the user works in another program.
        async Task Quiet() { await World.SettleAsync(700); }
        string Said(MailNotice n) => string.Join("|", World.All<TextBlock>(n).Where(t => t.IsVisible).Select(t => t.Text));
        async Task Fresh() { Now()?.Close(); await World.SettleAsync(60); }

        await w.DeliverAsync(Mail.Dana, Mail.Sam, "Cove proof is ready", "<p>Have a look</p>"); await World.UntilAsync(() => Now() is { IsLoaded: true }, "the notice"); await World.SettleAsync(150); var notice = Now()!;
        suite.Check(Said(notice).Contains(notice.Mail[0].From.Display, StringComparison.Ordinal) && Said(notice).Contains("Cove proof is ready", StringComparison.Ordinal) && Said(notice).Contains("Have a look", StringComparison.Ordinal), "a notice names the sender and the subject and shows how the text begins", Said(notice));
        suite.Check(!notice.IsActive && !notice.IsKeyboardFocusWithin && !notice.ShowActivated && !notice.ShowInTaskbar, "without taking the keyboard");
        var area = SystemParameters.WorkArea; suite.Check(notice.Left + notice.ActualWidth <= area.Right && notice.Top + notice.ActualHeight <= area.Bottom && notice.Left > area.Left + area.Width / 2 && notice.Top > area.Top + area.Height / 2, "in the corner of the screen", $"{notice.Left} {notice.Top} {notice.ActualWidth} {notice.ActualHeight}");
        // The flag on it, without going to the email.
        Button Flag() => World.All<Button>(notice).First(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Notice.Flag"); FlagShape Shape() => World.All<FlagSign>(notice).First().Shape; async Task<FlagState> Kept() => (await w.Desk.Work.Mailbox.HeaderAsync(notice.Mail[0].Key, default))!.Flag.State;
        var before = main.Reader.Row?.Key; suite.Equal(FlagShape.Plain, Shape(), "a new email carries no flag"); World.Click(Flag()); await World.UntilAsync(() => Shape() == FlagShape.Filled, "the flag"); suite.Equal(FlagState.Flagged, await Kept(), "one press flags it in the mailbox"); await World.ShotAsync(notice, Path.Combine(suite.Evidence, "notice-flagged.png"));
        suite.Check(Now() == notice && notice.IsVisible && !notice.IsActive && main.Reader.Row?.Key == before && notice.Mail[0].Unread && System.Windows.Automation.AutomationProperties.GetName(Flag()) == "Remove the flag", "its flag marks the email and leaves everything else as it was: the notice stays, the email stays unread");
        World.Click(Flag()); await World.UntilAsync(() => Shape() == FlagShape.Plain, "no flag"); suite.Equal(FlagState.None, await Kept(), "and a second press takes it off again");
        await w.DeliverAsync(Mail.Dana, Mail.Sam, "Long one", "<p>" + string.Concat(Enumerable.Repeat("The proofs of the second chapter are back from the printer and need another look. ", 8)) + "</p>"); await World.UntilAsync(() => notice.Mail.Count == 2, "the long one"); double two = notice.ActualHeight; await Fresh();
        await w.DeliverAsync(Mail.Dana, Mail.Sam, "Long two", "<p>" + string.Concat(Enumerable.Repeat("The proofs of the second chapter are back from the printer and need another look. ", 8)) + "</p>"); await World.UntilAsync(() => Now() is { IsLoaded: true }, "a notice of its own"); await World.SettleAsync(150); notice = Now()!;
        var words = World.All<TextBlock>(notice).First(t => System.Windows.Automation.AutomationProperties.GetAutomationId(t) == "Notice.Text"); suite.Check(words.ActualHeight is > 40 and < 56 && notice.ActualHeight < 200 * World.All<TextBlock>(notice).First().FontSize / 12, "a long text takes three lines of it and no more", $"{words.ActualHeight:0} of {notice.ActualHeight:0}");
        await World.ShotAsync(notice, Path.Combine(suite.Evidence, "notice-light.png"));
        await w.DeliverAsync(Mail.Marcus, Mail.Sam, "Board photos", "<p>x</p>"); await World.UntilAsync(() => notice.Mail.Count == 2, "the second message"); suite.Equal("Board photos", notice.Mail[0].Subject, "the next message joins the same window, newest first");
        suite.Equal(1, Application.Current.Windows.OfType<MailNotice>().Count(), "there is only ever one");
        await w.DeliverAsync(Mail.Leen, Mail.Sam, "ملاحظات على الترجمة", "<p>x</p>"); await w.DeliverAsync(Mail.Tom, Mail.Sam, "", "<p>x</p>"); await World.UntilAsync(() => notice.Mail.Count == 4, "more mail"); await World.SettleAsync(100);
        suite.Check(Said(notice).Contains("4 new messages", StringComparison.Ordinal) && Said(notice).Contains("(No subject)", StringComparison.Ordinal) && Said(notice).Contains("And 1 more", StringComparison.Ordinal), "several are counted and three are shown", Said(notice));
        Palette.Apply(new Settings { Theme = "Dark" }); await World.ShotAsync(notice, Path.Combine(suite.Evidence, "notice-several-dark.png")); Palette.Apply(w.Desk.Pref);

        // When nothing should appear.
        await Fresh(); await w.DeliverAsync(Mail.Freelance, Mail.Sam, "Note to myself", "<p>x</p>"); await Quiet(); suite.Check(Now() == null, "mail from one of my own addresses isn't announced");
        var rules = (IMailRules)w.Desk.Work.Provider; var rule = await rules.SaveRuleAsync(Mail.Sam, new("", "Junk it", true, 1, new(SubjectContains: "lottery"), null, new(MoveTo: w.Desk.Work.Folder(Mail.Sam, FolderKind.Junk)!.Id, Stop: true)), default);
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "A lottery", "<p>x</p>"); await Quiet(); suite.Check(Now() == null && w.Received(Mail.Sam, "A lottery").Single().Item.Folder == FolderKind.Junk, "nor is junk");
        state = 4; await w.DeliverAsync(Mail.Jonas, Mail.Sam, "During a presentation", "<p>x</p>"); await Quiet(); suite.Check(Now() == null, "Windows can hold it back, as during a presentation"); state = 5;
        w.Desk.Pref.Notifications = false; await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Switched off", "<p>x</p>"); await Quiet(); suite.Check(Now() == null, "and so can the preference"); w.Desk.Pref.Notifications = true;
        MailNotice.Stay = TimeSpan.FromMilliseconds(700); await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Passing by", "<p>x</p>"); await World.UntilAsync(() => Now() != null, "the notice"); await World.UntilAsync(() => Now() == null, "the notice to leave", 6); suite.Check(w.Received(Mail.Sam, "Passing by").Single().Item.Unread, "it goes away by itself and the message stays unread"); MailNotice.Stay = TimeSpan.FromSeconds(60);

        // A click opens exactly that message, wherever the user was. Two of these look the same.
        await w.DeliverAsync(Mail.Dana, Mail.Sam, "Same name", "<p>Older twin</p>"); await w.DeliverAsync(Mail.Dana, Mail.Sam, "Same name", "<p>Newer twin</p>"); await World.UntilAsync(() => Now()?.Mail.Count == 2, "both"); notice = Now()!;
        World.Click(World.ById<Button>(main, "Tab.Calendar")); await World.UntilAsync(() => main.CalendarShown, "the calendar"); var older = notice.Mail[1].Key; await World.SettleAsync(100);
        World.Click(World.All<Button>(notice).Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Notice.Message").ElementAt(1));
        await World.UntilAsync(() => main.Reader.Body.Shown == older, "the message"); suite.Check(main.Reader.Row?.Key == older && main.Rows.Count > 0 && !main.CalendarShown && Now() == null, "a click opens exactly that message, and the notice is gone");
        await rules.DeleteRuleAsync(Mail.Sam, rule.Id, default);
    }

    static async Task FollowUpsAsync(Suite suite)
    {
        string profile; ShiftedClock clock; MessageKey late;
        await using (var w = await World.OpenAsync(suite, "followups", prefs: p => p.Theme = "Light"))
        {
            profile = w.Profile; clock = w.Clock; var main = w.Main; var desk = w.Desk; await w.IndexedAsync(); var book = CalendarBook.For(desk); var r = book.Reminders; book.State.Remind = false;
            await w.DeliverAsync(Mail.Dana, Mail.Sam, "Please confirm the paper", "<p>By Friday</p>"); await w.DeliverAsync(Mail.Tom, Mail.Sam, "Please confirm the ink", "<p>By Monday</p>");
            var a = w.Received(Mail.Sam, "Please confirm the paper").Single().Item.Key; var b = w.Received(Mail.Sam, "Please confirm the ink").Single().Item.Key;
            bool Has(MessageKey k) => r.Window?.Items.Any(i => i.Mail?.Key == k) == true; void Only(MessageKey k) { var list = r.Window!.List; list.SelectedItems.Clear(); list.Items.OfType<ListBoxItem>().First(i => ((Reminder)i.Tag).Mail?.Key == k).IsSelected = true; }
            async Task Look() { await World.SettleAsync(80); await r.CheckAsync(); await World.SettleAsync(120); }
            async Task Pass(double minutes) { clock.Advance(TimeSpan.FromMinutes(minutes)); await Look(); }

            // Through the dialog, the way the reminder is set.
            var at = desk.Work.Now.LocalDateTime.AddMinutes(12); var row = await w.RowAsync(a);
            var d = await SignatureAndFolderChecks.DialogAsync(() => World.Click(SignatureAndFolderChecks.Item(Commands.FlagMenu(main, [row]), "Choose a date…")));
            var remind = World.All<CheckBox>(d).Single(); var time = World.All<TextBox>(d).Single(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Reminder time"); var day = World.All<DatePicker>(d).Single();
            remind.IsChecked = true; day.SelectedDate = desk.Work.Now.LocalDateTime.AddMinutes(-90).Date; time.Text = desk.Work.Now.LocalDateTime.AddMinutes(-90).ToString("HH:mm"); World.Click(World.ById<Button>(d, "Dialog.Save"));
            suite.Check(d.IsVisible && World.All<TextBlock>(d).Any(t => t.Text.Contains("hasn't passed", StringComparison.Ordinal)), "a reminder in the past is refused");
            day.SelectedDate = at.Date; time.Text = at.ToString("HH:mm"); World.Click(World.ById<Button>(d, "Dialog.Save")); await World.UntilAsync(() => !d.IsVisible, "the dialog to close");
            await World.UntilAsync(() => w.Service.Inspect(Mail.Sam).Single(i => i.Key == a) != null && desk.Work.Mailbox.HeaderAsync(a, default).GetAwaiter().GetResult()?.Flag.Reminder != null, "the flag");
            await Look(); suite.Check(r.Window == null, "nothing appears before the time");
            await Pass(13); suite.Check(r.Window?.Items.Count == 1 && Has(a), "at the time chosen, the reminder window shows exactly that message");
            suite.Check(!r.Window!.IsActive, "and leaves the keyboard alone");
            string said = System.Windows.Automation.AutomationProperties.GetName(r.Window.List.Items.OfType<ListBoxItem>().Single()); suite.Check(said.Contains("Please confirm the paper", StringComparison.Ordinal) && said.Contains("From ", StringComparison.Ordinal), "it names the subject and the sender", said);
            suite.Check(!book.State.Remind, "switching off calendar reminders doesn't silence follow-ups");
            await World.ShotAsync(r.Window, Path.Combine(suite.Evidence, "followup-reminder-light.png"));

            await main.NavigateAsync(new Place(new ListScope(ScopeKind.Sent))); Only(a); World.Click(World.ById<Button>(r.Window, "Reminder.Open")); await World.UntilAsync(() => main.Reader.Body.Shown == a, "the message"); suite.Check(main.Reader.Row?.Key == a && Has(a), "a click on its name shows exactly that message and leaves the reminder there");
            Only(a); r.Window!.Wait.SelectedIndex = 1; World.Click(r.Window.Snooze); await Look(); suite.Check(!Has(a), "Snooze puts it off"); await Pass(9); suite.Check(!Has(a), "for the time chosen"); await Pass(2); suite.Check(Has(a), "and then it comes back");

            await desk.SetFlagAsync([await w.RowAsync(b)], new(FlagState.Flagged, null, desk.Work.Now.AddMinutes(5))); await Pass(6); suite.Check(r.Window!.Items.Count == 2 && Has(b), "another one joins the same window");
            r.Window.Close(); await World.SettleAsync(120); await Look(); suite.Check(r.Window == null, "closing the window"); await Pass(6); suite.Check(Has(a) && Has(b), "only puts them off for five minutes");
            await desk.SetFlagAsync([await w.RowAsync(b)], new(FlagState.Complete)); await Look(); suite.Check(!Has(b) && Has(a), "completing the follow-up ends its reminder");
            Only(a); World.Click(r.Window!.Dismiss); await Look(); await Pass(60); suite.Check(r.Window == null, "Dismiss ends it for good");
            suite.Equal(FlagState.Flagged, (await w.RowAsync(a)).Header.Flag.State, "and the message keeps its flag");
            await desk.SetFlagAsync([await w.RowAsync(b)], new(FlagState.Flagged, desk.Work.Now.AddDays(1), desk.Work.Now.AddMinutes(10))); await Look(); late = b; await World.SettleAsync(200);
        }
        clock.Advance(TimeSpan.FromDays(5)); CalendarReminders.Automatic = true;
        await using (var w = await World.OpenAsync(suite, "followups", profile, p => p.Theme = "Dark", clock: clock))
        {
            var r = CalendarBook.For(w.Desk).Reminders; await w.IndexedAsync(); await World.SettleAsync(300); await r.CheckAsync(); await World.UntilAsync(() => r.Window is { IsLoaded: true }, "the reminder after the restart");
            suite.Check(r.Window!.Items.Count == 1 && r.Window.Items[0].Mail?.Key == late, "a reminder that came while Correspo was closed for five days appears at the next start, and a dismissed one doesn't", string.Join("|", r.Window.Items.Select(i => i.Mail?.Header.Subject)));
            await World.ShotAsync(r.Window, Path.Combine(suite.Evidence, "followup-reminder-dark.png"));
        }
        CalendarReminders.Automatic = false;
        await using (var w = await World.OpenAsync(suite, "followups", profile, clock: clock, wrap: p => ServiceSigns.Around(p, true)))
        {
            var r = CalendarBook.For(w.Desk).Reminders; await World.SettleAsync(300); await r.CheckAsync(); await World.SettleAsync(100); suite.Check(r.Window == null, "a mailbox Correspo only reads is left to Outlook's own reminders");
        }
    }
}
