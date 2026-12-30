using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Correspo.Controlled;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Several accounts in one window: the strip, what changes with it, and that nothing of one account shows up in another.</summary>
sealed class AccountStripChecks : IChecks
{
    public string Area => "Several accounts";
    public int Minimum => 42;
    const string Sam = "sam.haddad@northline.example", Reports = "reports@northline.example", Freelance = "sam@haddad.example", Personal = "sam@letterbox.example";

    public async Task RunAsync(Suite suite)
    {
        PracticeWorld.WithPersonal = true;
        try { await StripAsync(suite); await OlderAsync(suite); await AloneAsync(suite); await ArchiveAsync(suite); } finally { PracticeWorld.WithPersonal = false; }
    }

    static async Task StripAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "strip", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync(); await World.SettleAsync(300);
        var strip = main.Accounts; string Names() => string.Join("|", World.All<TextBlock>(strip).Where(t => t.FontSize == Correspo.Shell.Type.Caption).Select(t => t.Text));
        Button Cell(string id) => World.ById<Button>(strip, "Account." + id); async Task Choose(string id) { World.Click(Cell(id)); await World.UntilAsync(() => main.Viewed == (id == "All" ? null : id), "the account"); await World.SettleAsync(500); }
        HashSet<string> Held() => [.. main.Rows.Select(r => r.Key.Account)];
        suite.Equal("All|Northline|Haddad|Personal|Add", Names(), "the strip names everything together, each account and the way to add one");
        suite.Check(strip.IsVisible && World.ById<Button>(main, "Nav.Accounts") is { IsVisible: true } b && b.TranslatePoint(default, main).X < World.ById<Button>(main, "Nav.Sidebar").TranslatePoint(default, main).X, "its button stands left of the menu button");
        suite.Check(main.Viewed == null && Held().IsSupersetOf([Sam, Freelance, Personal]), "it starts with the mail of all accounts together", string.Join(",", Held()));
        var marks = World.All<MessageRowView>(main.List).Where(r => r.IsVisible).ToList();
        suite.Check(marks.Count > 4 && marks.All(r => r.OwnerMark.IsVisible && r.OwnerMark.ToolTip is string), "together, every row says which account it belongs to", $"{marks.Count(r => r.OwnerMark.IsVisible)} of {marks.Count}");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "accounts-all-light.png"));
        int all = main.Rows.Count;

        await Choose(Personal);
        suite.Check(main.Rows.Count > 5 && Held().SetEquals([Personal]), "an account shows its own mail and no other", string.Join(",", Held()));
        suite.Check(World.All<MessageRowView>(main.List).All(r => !r.OwnerMark.IsVisible), "inside one account the rows don't repeat its name");
        var mine = main.SubjectList.Items.Cast<SubjectItem>().Select(s => s.Folder.Name).ToList();
        suite.Check(mine.Contains("Mum's birthday on Saturday") && mine.Contains("Flat 7: the lift") && !mine.Any(s => s.Contains("Cove")), "the subjects are those of the account", string.Join(", ", mine));
        suite.Equal("Search Personal", World.All<TextBlock>(main).First(t => t.IsVisible && t.Text.StartsWith("Search ") && t.Text != "Search subjects" && t.Text != "Search").Text, "the search says that it looks in this account");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "accounts-personal-light.png"));
        main.Query.Focus(); main.Query.Text = "Cove"; await World.SettleAsync(900); suite.Equal(0, main.Rows.Count, "a search in one account finds nothing from another"); suite.Check(main.ListSummary.StartsWith("No matches in Personal", StringComparison.Ordinal), "and says which account it searched", main.ListSummary);
        main.Query.Text = ""; await World.SettleAsync(700);
        suite.Check(main.Viewed == Personal && Held().SetEquals([Personal]), "after the search the account is still the one shown");

        var unread = World.ById<Button>(main, "Go.Unread"); World.Click(unread); await World.SettleAsync(500); int fresh = main.Rows.Count(r => r.Header.Unread);
        suite.Check(fresh > 0 && strip.CountOf(Personal) == fresh.ToString(), "the badge counts what the account's Unread list holds", $"{strip.CountOf(Personal)} and {fresh}");
        await Choose(Sam); suite.Check(main.Place.Scope.Kind == ScopeKind.Unread && main.Rows.Count > 0 && Held().IsSubsetOf([Sam, Reports]), "Unread stays Unread when the account changes", $"{main.Place.Scope.Kind}: {string.Join(",", Held())}");
        World.Click(World.ById<Button>(main, "Go.Latest")); await World.SettleAsync(500);
        suite.Check(Held().IsSubsetOf([Sam, Reports]) && Held().Contains(Sam), "a shared mailbox is shown with the account it is reached through", string.Join(",", Held()));
        await main.TravelAsync(false); await main.TravelAsync(false); await World.SettleAsync(500);
        suite.Check(main.Viewed == Personal && Held().SetEquals([Personal]), "Back returns to the account that was shown before", main.Viewed ?? "all");

        // What an account's subjects say they hold is what opening them shows.
        await Choose(Sam); var wrong = new List<string>(); var box = w.Desk.Work.Mailbox;
        foreach (var s in await box.SubjectsAsync(SubjectOrder.LatestActivity, Sam, default))
        {
            var list = await box.ListAsync(ListScope.Subject(s.Id) with { Account = Sam }, BoxFilter.All, default); int n = list.Rows.Count(r => !r.Header.Draft), u = list.Rows.Count(r => r.Header.Unread && !r.Header.Draft);
            if (n != s.Count || u != s.Unread) wrong.Add($"{s.Name}: {s.Count}/{s.Unread} against {n}/{u}");
        }
        suite.Check(wrong.Count == 0, "each subject of an account counts the emails it shows there", string.Join("; ", wrong.Take(5)));
        var whole = await box.SubjectsAsync(SubjectOrder.LatestActivity, default); var parts = new HashSet<string>(); foreach (var a in new[] { Sam, Freelance, Personal }) parts.UnionWith((await box.SubjectsAsync(SubjectOrder.LatestActivity, a, default)).Select(s => s.Id));
        suite.Check(parts.SetEquals(whole.Select(s => s.Id)), "no subject is lost between the accounts", $"{parts.Count} and {whole.Count}");

        // New mail starts in the account that is shown.
        await Choose(Personal); World.Click(World.ById<Button>(main, "Go.Drafts")); await World.SettleAsync(400);
        var draft = await w.Desk.ComposeAsync(main, ComposeMode.New, null, main.Viewed); await World.SettleAsync(700);
        suite.Equal(Personal, draft?.From.Address, "a new message is written from the account that is shown"); suite.Equal(1, main.Rows.Count, "and its draft is in that account"); await Choose(Freelance);
        suite.Check(main.Rows.All(r => r.Key.Account == Freelance), "and in no other"); await w.Desk.DiscardAsync(draft!.Id); await World.SettleAsync(300);

        // Folders: only those of the account, and a new one lands there.
        await Choose(Personal); if (!w.Desk.Pref.FoldersOpen) World.Click(World.ById<Button>(main, "Go.Folders")); await World.SettleAsync(200);
        var folders = World.All<Button>(main).Where(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == "Go.Folder").Select(x => (string)x.Tag).ToList();
        suite.Check(folders.Count >= 7 && folders.All(f => f.StartsWith(Personal + "|")), "the mail folders are those of the account", folders.Count.ToString());
        NewFolder.Answer = _ => ("Cycling", false); World.Click(World.ById<Button>(main, "Folders.Add")); await World.UntilAsync(() => box.Folders.Any(f => f.Name == "Cycling"), "the folder"); NewFolder.Answer = null;
        suite.Equal(Personal, box.Folders.First(f => f.Name == "Cycling").Account, "a new folder is made in the account that is shown");

        // Mail of another account that is opened from a notice.
        var other = (await box.ListAsync(ListScope.Latest with { Account = Sam }, BoxFilter.All, default)).Rows[3]; await main.OpenMessageAsync(other.Key); await World.SettleAsync(500);
        suite.Check(main.Viewed == null && main.Reader.Row?.Key == other.Key, "a notice about another account's mail leads to it", main.Viewed ?? "all");

        // Put away and brought back.
        double before = main.ListPane.TranslatePoint(default, main).X; World.Click(World.ById<Button>(main, "Nav.Accounts")); await World.SettleAsync(200);
        suite.Check(!strip.IsVisible && Math.Abs(before - main.ListPane.TranslatePoint(default, main).X - 68) < 1.5, "the button puts the strip away and the mail takes the room"); suite.Check(w.Desk.Pref.AccountsHidden, "that is kept for the next start");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "accounts-hidden-light.png"));
        World.Click(World.ById<Button>(main, "Nav.Accounts")); await World.SettleAsync(200); suite.Check(strip.IsVisible, "and brings it back");

        // Names.
        w.Desk.Pref.AccountNames[Freelance] = "Editing"; w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(200); suite.Equal("All|Northline|Editing|Personal|Add", Names(), "an account can be given a name");
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "accounts-all-dark.png")); await Choose(Freelance); await World.ShotAsync(main, Path.Combine(suite.Evidence, "accounts-editing-dark.png"));
        World.Click(World.ById<Button>(main, "Tab.Calendar")); await World.SettleAsync(500); suite.Check(!strip.IsVisible && !World.ById<Button>(main, "Nav.Accounts").IsVisible, "over the calendar, which has its own list of calendars, the strip is not there"); World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(300);
        suite.Check(strip.IsVisible, "and it is back with the mail"); main.Width = 760; await World.SettleAsync(300); suite.Check(!strip.IsVisible, "a narrow window gives its room to the mail"); main.Width = 1440; await World.SettleAsync(200);
        suite.Check(strip.Cells.All(c => System.Windows.Automation.AutomationProperties.GetName(c).Length > 0), "every square has a spoken name");
        suite.Check(all > 200, "the other accounts still have their mail", all.ToString());
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    /// <summary>A practice mailbox from before 0.7.0 gets the account when it is opened, and keeps everything it had.</summary>
    static async Task OlderAsync(Suite suite)
    {
        string profile = suite.Folder("older"); int before, unread; PracticeWorld.WithPersonal = false;
        await using (var old = await World.OpenAsync(suite, "older", profile)) { before = old.Service.Inspect(Sam).Count; unread = old.Service.Inspect(Sam).Count(i => i.Unread); suite.Equal(2, AccountFace.Of(old.Desk.Work.Mailbox.Accounts, old.Desk.Pref).Count, "older: two accounts"); }
        PracticeWorld.WithPersonal = true; await using var w = await World.OpenAsync(suite, "older", profile); await World.SettleAsync(400);
        suite.Equal(3, AccountFace.Of(w.Desk.Work.Mailbox.Accounts, w.Desk.Pref).Count, "an older practice mailbox gets the personal account"); suite.Check(w.Service.Inspect(Sam).Count == before && w.Service.Inspect(Sam).Count(i => i.Unread) == unread, "and its other mail stays exactly as it was");
        suite.Check(w.Service.Inspect(Personal).Count > 8, "with its mail in it", w.Service.Inspect(Personal).Count.ToString());
    }
    interface IWhole : IMailProvider, IDirectory, ICalendar, IAutomaticReplies, IMailRules;
    /// <summary>Lists one of two accounts the way classic Outlook lists an online archive: under the name and the address of the same person.</summary>
    class WithArchive : DispatchProxy
    {
        IMailProvider inner = null!;
        public static IMailProvider Over(IMailProvider inner) { var made = Create<IWhole, WithArchive>(); ((WithArchive)(object)made).inner = inner; return made; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            object? result; try { result = method!.Invoke(inner, args); } catch (TargetInvocationException ex) when (ex.InnerException != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex.InnerException); throw; }
            return method.Name == nameof(IMailProvider.AccountsAsync) ? Listed((Task<IReadOnlyList<Account>>)result!) : result;
        }
        static async Task<IReadOnlyList<Account>> Listed(Task<IReadOnlyList<Account>> asked)
        {
            var all = await asked; var mine = all.First(a => a.Id == Sam);
            return Correspo.Live.OutlookSession.Parts([mine, .. all.Where(a => a.Id == Freelance).Select(a => a with { Name = "Online Archive - " + Sam, Address = mine.Address, Identities = mine.Identities })]);
        }
    }
    /// <summary>"why am i seeing two email accounts?" Outlook had listed the online archive beside the mailbox.</summary>
    static async Task ArchiveAsync(Suite suite)
    {
        Account One(string id, string address, bool shared = false) => new(id, id, new("Sam Haddad", address), []) { Shared = shared };
        string Said(params Account[] all) => string.Join(" ", Correspo.Live.OutlookSession.Parts(all).Select(a => a.Id + (a.Own ? "" : a.Part ? "(part)" : "(shared)")));
        suite.Equal("mail archive(part) old(part) other reports(shared) none", Said(One("mail", Sam), One("archive", Sam.ToUpperInvariant()), One("old", Sam), One("other", Freelance), One("reports", Reports, true), One("none", "")), "an archive and a data file of the same person are parts of the account, and other addresses, shared mailboxes and files without an address aren't");
        await using var w = await World.OpenAsync(suite, "archive", wrap: WithArchive.Over); var main = w.Main; await w.IndexedAsync(); await World.SettleAsync(400); var accounts = w.Desk.Work.Mailbox.Accounts;
        suite.Check(accounts.Count == 2 && accounts[1].Part && AccountFace.Of(accounts, w.Desk.Pref).Count <= 1 && !main.Accounts.IsVisible && !World.ById<Button>(main, "Nav.Accounts").IsVisible, "an archive is no second account: there is no strip and no button for it", $"{accounts.Count} listed, {AccountFace.Of(accounts, w.Desk.Pref).Count} shown");
        suite.Check(main.Rows.Any(r => r.Key.Account == Freelance) && main.Rows.Any(r => r.Key.Account == Sam), "its mail is in the list with everything else"); suite.Check(World.All<MessageRowView>(main.List).All(r => !r.OwnerMark.IsVisible), "and no row says which of the two it is from");
        if (!w.Desk.Pref.FoldersOpen) World.Click(World.ById<Button>(main, "Go.Folders")); await World.SettleAsync(300); suite.Check(World.All<Button>(main).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Go.Folder" && ((string)b.Tag).StartsWith(Freelance + "|", StringComparison.Ordinal)), "its folders can still be reached");
        var old = main.Rows.First(r => r.Key.Account == Freelance); var draft = await w.Desk.ComposeAsync(main, ComposeMode.Reply, old.Row, null); await World.SettleAsync(500);
        suite.Equal($"{Sam} {Sam}", $"{draft!.Account} {draft.From.Address}", "a reply to an email in the archive is written from the account it belongs to"); var senders = main.Compose!.FromMenu().OfType<MenuItem>().Select(i => (string)i.Header).ToList(); suite.Check(senders.Count > 0 && senders.Distinct().Count() == senders.Count && !senders.Any(h => h.Contains("Archive", StringComparison.Ordinal)), "and From offers each address once and no archive", string.Join(", ", senders)); await w.Desk.DiscardAsync(draft.Id);
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors with an archive", string.Join("\n", World.Unhandled.Take(3)));
    }
    static async Task AloneAsync(Suite suite)
    {
        ControlledService? service = null; await using var w = await World.OpenAsync(suite, "alone", prepare: s => service = s, wrap: _ => service!.Connect(Freelance));
        suite.Check(!w.Main.Accounts.IsVisible && !World.ById<Button>(w.Main, "Nav.Accounts").IsVisible, "with one account there is no strip and no button"); 
        foreach (var (address, name, label) in new[] { ("dana@gmail.com", "Dana Whitfield", "Gmail"), ("dana@northline.co.uk", "Dana Whitfield", "Northline"), ("dana@mail.cove.example", "Dana Whitfield", "Cove"), ("dana@cove.example", "Work", "Work") })
            suite.Equal(label, AccountFace.Short(new("1", name, new("Dana Whitfield", address), [])), $"{address} is called {label}");
    }
}
