using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Controlled;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Signatures, folders, notices and reminders when things happen at an awkward moment.</summary>
sealed class OrganisingUnderStrainChecks : IChecks
{
    public string Area => "Organising under strain";
    public int Minimum => 23;
    public int Order => 22;

    public async Task RunAsync(Suite suite)
    {
        try { await SignaturesAsync(suite); await FoldersAsync(suite); await NoticesAsync(suite); }
        finally { MailNotice.State = null; Dialog.Answer = null; }
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    static async Task SignaturesAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "strain-own", prefs: p => p.HoldSeconds = 5); var main = w.Main; var desk = w.Desk; await w.IndexedAsync(); await desk.SettleSignaturesAsync(desk.Work);
        string other = desk.Pref.SignedBy("practice", Mail.Freelance).New!;
        static void From(ComposeView c, string account) => World.Click(c.FromMenu().OfType<MenuItem>().First(i => ((string)i.Header).Contains(account, StringComparison.Ordinal)));
        static async Task<string> Held(ComposeView c) { string h = await c.Editor.HtmlAsync(); return $"{h.Count("data-signature")} {(h.Contains("Haddad Editing", StringComparison.Ordinal) || !h.Contains("Northline", StringComparison.Ordinal) ? "own" : "Northline")}"; }

        // The fields can be used before the text has loaded.
        ComposeView c = null!; bool early = false;
        for (int i = 0; i < 6 && !early; i++)
        {
            await desk.ComposeAsync(main, ComposeMode.New, null, Mail.Sam); c = main.Compose!; await World.UntilAsync(() => c.Draft != null, "the draft");
            if (early = !c.Ready) From(c, Mail.Freelance);
        }
        await World.UntilAsync(() => c.Ready, "the text"); await World.SettleAsync(500);
        if (early) suite.Equal("1 own", await Held(c), "From changed while the text still loads brings its own signature too"); else suite.Untested("From changed while the text still loads brings its own signature too", "The text was always there first.");
        await c.SaveAsync(); suite.Check(c.Draft!.Account == Mail.Freelance && c.Draft.SignatureId == other, "and the saved draft agrees");

        // The default can change while a message is open.
        var old = main.Compose; await desk.ComposeAsync(main, ComposeMode.New, null, Mail.Sam); c = await main.ComposedAsync(old); suite.Equal("1 Northline", await Held(c), "a message begins with the default of that moment");
        desk.Pref.Signatures["practice|" + Mail.Sam] = new(); From(c, Mail.Freelance); await World.SettleAsync(500);
        suite.Equal("1 own", await Held(c), "and still gives it up for another sender after that default was changed");
    }

    static async Task FoldersAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "strain-folders", prefs: p => p.FoldersOpen = true); var main = w.Main; var desk = w.Desk; var work = desk.Work; await w.IndexedAsync(); var rules = (IMailRules)work.Provider;
        MailFolder? Named(string name) => work.Mailbox.Folders.FirstOrDefault(f => f.Account == Mail.Sam && f.Name == name);
        MailFolder At(MessageKey k) => w.Service.Inspect(k.Account).Single(i => i.Key == k).Folder;
        async Task<MailFolder> Make(string name) { await work.Provider.CreateFolderAsync(Mail.Sam, null, name, default); await work.Mailbox.SyncAsync(default); return Named(name)!; }
        // Another device moves mail while a question is on screen here.
        void Elsewhere(MessageKey key, string folder) => Task.Run(async () => { await using var device = w.Service.Connect(Mail.Sam); await foreach (var _ in device.SyncAsync(Mail.Sam, null, default)) { } await device.ApplyAsync(new MailChange.Move([key], folder), default); await work.Mailbox.SyncAsync(default); }).GetAwaiter().GetResult();
        var letters = w.Service.Inspect(Mail.Sam).Where(i => i.Folder.Kind == FolderKind.Inbox).Take(5).Select(i => i.Key).ToList(); string junk = work.Folder(Mail.Sam, FolderKind.Junk)!.Id, inbox = work.Folder(Mail.Sam, FolderKind.Inbox)!.Id;

        // ---- Mail on the move while the question is open ----
        var folder = await Make("Proofs"); await desk.MoveAsync([await w.RowAsync(letters[0])], folder);
        Dialog.Answer = (_, _) => { Elsewhere(letters[1], folder.Id); return 0; };
        await desk.DeleteFolderAsync(main, folder); suite.Check(At(letters[0]).Kind == FolderKind.Deleted && At(letters[1]).Kind == FolderKind.Deleted && Named("Proofs") == null, "mail that arrives during the question goes to Deleted Items with the rest");
        await desk.UndoAsync(); await World.UntilAsync(() => Named("Proofs") != null, "the folder"); suite.Check(At(letters[0]).Id == Named("Proofs")!.Id && At(letters[1]).Id == Named("Proofs")!.Id, "and Undo brings it back with the rest");

        foreach (var k in letters.Skip(2).Take(2)) await desk.MoveAsync([await w.RowAsync(k)], work.Folder(Mail.Sam, FolderKind.Junk)!);
        Dialog.Answer = (_, _) => { Elsewhere(letters[2], inbox); return 0; };
        await desk.EmptyAsync(main, work.Folder(Mail.Sam, FolderKind.Junk)!);
        suite.Check(At(letters[2]).Id == inbox && w.Service.Inspect(Mail.Sam).All(i => i.Key != letters[3]), "Empty spares a message that was taken out of Junk while it asked");

        // ---- Undo after the user has decided otherwise ----
        Dialog.Answer = (_, _) => 0; folder = Named("Proofs")!;
        async Task<MailRule> Rule(string name) => await rules.SaveRuleAsync(Mail.Sam, new("", name, true, 9, new(From: "nobody@nowhere.example"), null, new(MoveTo: folder.Id)), default);
        var kept = await Rule("Kept"); var changed = await Rule("Changed"); var gone = await Rule("Gone"); string archive = work.Folder(Mail.Sam, FolderKind.Archive)!.Id;
        await desk.DeleteFolderAsync(main, folder); await rules.SaveRuleAsync(Mail.Sam, changed with { Then = new(MoveTo: archive) }, default); await rules.DeleteRuleAsync(Mail.Sam, gone.Id, default);
        await desk.UndoAsync(); await World.UntilAsync(() => Named("Proofs") != null, "the folder"); await World.SettleAsync(150); var now = await rules.RulesAsync(Mail.Sam, default);
        suite.Check(now.Single(r => r.Id == kept.Id) is { Enabled: true } k1 && k1.Then.MoveTo == Named("Proofs")!.Id, "Undo connects an untouched rule again");
        suite.Check(now.Single(r => r.Id == changed.Id).Then.MoveTo == archive && now.All(r => r.Id != gone.Id), "but leaves one alone that was pointed elsewhere or deleted since");

        // ---- Without a connection ----
        await desk.DeleteFolderAsync(main, Named("Proofs")!); w.Service.Faults.Offline = true; await desk.UndoAsync(); await World.SettleAsync(60);
        suite.Check(!main.StatusText.StartsWith("Undone", StringComparison.Ordinal) && desk.UndoTitle == "Delete folder", "Undo that can't reach the mailbox says so and can be tried again", main.StatusText);
        w.Service.Faults.Offline = false; await work.Mailbox.SyncAsync(default); await Make("proofs"); await desk.UndoAsync(); await work.Mailbox.SyncAsync(default);
        suite.Check(work.Mailbox.Folders.Count(f => f.Account == Mail.Sam && f.Name.Equals("proofs", StringComparison.OrdinalIgnoreCase)) == 1 && At(letters[0]).Id == Named("proofs")!.Id && main.StatusText.StartsWith("Undone", StringComparison.Ordinal), "the second attempt works, even when the user has made the folder again by hand", main.StatusText);

        await desk.MoveAsync([await w.RowAsync(letters[4])], FolderKind.Archive, "Archived"); w.Service.Faults.Offline = true; await desk.UndoAsync(); await World.SettleAsync(60);
        suite.Check(At(letters[4]).Id == archive && main.StatusText.Contains("did not change", StringComparison.Ordinal) && desk.UndoTitle == "Archived", "an undo the mailbox didn't make is never called done", main.StatusText);
        w.Service.Faults.Offline = false; await work.Mailbox.SyncAsync(default); await desk.UndoAsync(); suite.Equal(inbox, At(letters[4]).Id, "and works once the mailbox is back");
        Dialog.Answer = null;

        // ---- By keyboard ----
        Button? Row() => World.All<Button>(main).FirstOrDefault(b => b.IsVisible && AutomationProperties.GetName(b).StartsWith("proofs", StringComparison.Ordinal));
        await World.UntilAsync(() => Row() != null, "the folder's row"); await World.SettleAsync(500); var row = Row()!; Keyboard.Focus(row);
        if (!row.IsKeyboardFocused) suite.Untested("walking through the folders survives mail that arrives", "Windows didn't give the row the keyboard.");
        else
        {
            await w.DeliverAsync(Mail.Dana, Mail.Sam, "Meanwhile", "<p>x</p>"); await World.UntilAsync(() => Row() is { } r && r != row, "the refreshed folders"); await World.SettleAsync(200);
            suite.Check(Row()!.IsKeyboardFocused, "walking through the folders survives mail that arrives", Keyboard.FocusedElement?.ToString());
        }
    }

    static async Task NoticesAsync(Suite suite)
    {
        MailNotice.State = () => 5; MailNotice.Stay = TimeSpan.FromSeconds(60);
        await using var w = await World.OpenAsync(suite, "strain-notice", prefs: p => p.Notifications = true); var main = w.Main; var desk = w.Desk; await w.IndexedAsync(); MailNotice? Now() => MailNotice.Current(desk);
        await w.DeliverAsync(Mail.Dana, Mail.Sam + "," + Mail.Freelance, "To both of us", "<p>x</p>"); await World.UntilAsync(() => Now() != null, "the notice"); await World.SettleAsync(700);
        suite.Check(w.Received(Mail.Sam, "To both of us").Count == 1 && w.Received(Mail.Freelance, "To both of us").Count == 1 && Now()!.Mail.Count == 1, "one email in two of my mailboxes is announced once", string.Join("|", Now()!.Mail.Select(m => m.Key)));
        Now()!.Close();

        // The message can be gone from its place before the click.
        await w.DeliverAsync(Mail.Dana, Mail.Sam, "Twin", "<p>Older</p>"); await w.DeliverAsync(Mail.Dana, Mail.Sam, "Twin", "<p>Newer</p>"); await World.UntilAsync(() => Now()?.Mail.Count == 2, "both"); var newer = Now()!.Mail[0].Key;
        await desk.MoveAsync([await w.RowAsync(newer)], FolderKind.Deleted, "Moved to Deleted Items"); await World.SettleAsync(300);
        World.Click(World.All<Button>(Now()!).First(b => AutomationProperties.GetAutomationId(b) == "Notice.Message")); await World.UntilAsync(() => main.Reader.Row?.Header.Subject == "Twin" && main.Reader.Body.Shown == main.Reader.Row.Key, "the message");
        suite.Equal(newer, main.Reader.Row!.Key, "a notice opens its own message even when that was deleted meanwhile, never a similar one");

        // ---- Reminders ----
        var book = CalendarBook.For(desk); var r = book.Reminders; book.State.Remind = false; var a = w.Received(Mail.Sam, "To both of us").Single().Item.Key; var b2 = w.Received(Mail.Sam, "Twin")[0].Item.Key;
        async Task Look() { await World.SettleAsync(100); await r.CheckAsync(); await World.SettleAsync(100); }
        await desk.SetFlagAsync([await w.RowAsync(a)], new(FlagState.Flagged, null, desk.Work.Now.AddMinutes(5))); await desk.MoveAsync([await w.RowAsync(a)], FolderKind.Deleted, "Moved to Deleted Items"); w.Clock.Advance(TimeSpan.FromMinutes(6)); await Look();
        suite.Check(r.Window == null, "a follow-up in Deleted Items reminds nobody"); await desk.UndoAsync(); await Look(); suite.Check(r.Window?.Items.Single().Mail?.Key == a, "and is back when the message is");
        await desk.SetFlagAsync([await w.RowAsync(b2)], new(FlagState.Flagged, null, desk.Work.Now.AddMinutes(5))); w.Clock.Advance(TimeSpan.FromMinutes(6)); await Look(); suite.Equal(2, r.Window!.Items.Count, "two reminders");
        var list = r.Window.List; var item = (ListBoxItem)list.Items[0]; Keyboard.Focus(item); bool keys = item.IsKeyboardFocused; if (keys) World.Key(item, Key.Down); else list.SelectedIndex = 1; var chosen = ((Reminder)((ListBoxItem)list.SelectedItem).Tag).Key;
        if (keys) suite.Equal(1, list.SelectedIndex, "the arrow keys walk through the reminders"); else suite.Untested("the arrow keys walk through the reminders", "Windows didn't give the row the keyboard.");
        if (!keys) suite.Untested("the reminder list keeps the keyboard when it is brought up to date", "Windows didn't give the row the keyboard.");
        else { await r.CheckAsync(); suite.Check(Keyboard.FocusedElement is ListBoxItem { Tag: Reminder now } && now.Key == chosen, "the reminder list keeps the keyboard when it is brought up to date", Keyboard.FocusedElement?.ToString()); }
        World.Key((ListBoxItem)list.SelectedItem, Key.Delete); await Look(); suite.Check(r.Window?.Items.Count == 1 && r.Window.Items[0].Key != chosen, "so Delete dismisses the reminder that is selected");
        r.Window?.Close(); MailNotice.Stay = TimeSpan.FromSeconds(8);
    }
}
