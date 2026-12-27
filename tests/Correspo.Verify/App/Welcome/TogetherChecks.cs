using System.IO;
using System.Windows.Controls;
using Correspo.Outgoing;
using Correspo.Shell;
using Correspo.SignIn;

namespace Correspo.Verify;

/// <summary>
/// Several real accounts in one window. The services are stand-ins on this PC: one offers everything, the other only mail.
/// Nothing that existed for one account alone may be lost when a second one joins it, and one that can't be reached holds up nothing of the other.
/// </summary>
sealed class TogetherChecks : IChecks
{
    public string Area => "Accounts together";
    public int Minimum => 54;
    const string Work = "sam@northwind.example", Home = "sam@homebox.example";

    public async Task RunAsync(Suite suite)
    {
        PracticeWorldSwitch.Personal = true;
        try { await MovedAsync(suite); await InterruptedAsync(suite); await JoinedAsync(suite); }
        finally { PracticeWorldSwitch.Personal = false; AccountSetup.Provider = null; AccountSetup.Probe = null; Dialog.Answer = null; }
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
    static MailAccount Entry(string address, MailService service) { var usual = MailServices.Servers(address, service); return new(AccountBook.NewId(), service, address, "Sam Haddad", address, false) { Incoming = usual.Incoming, Outgoing = usual.Outgoing }; }
    static AccountBook BookIn(string profile, params MailAccount[] all) { var book = new AccountBook(profile); foreach (var a in all) book.Keep(a, null, "pw"); return book; }
    static Draft Letter(string account, string from, string subject) => new() { Id = Guid.NewGuid(), Account = account, From = new("Sam Haddad", from), To = [new("Dana", "dana@cove.example")], Subject = subject, Html = "<p>Text</p>" };

    /// <summary>The files of the first account become those of all, without a window.</summary>
    static async Task MovedAsync(Suite suite)
    {
        string profile = suite.Folder("moved"); var clock = TimeProvider.System; var (a, b) = (Entry(Work, MailService.Other), Entry(Home, MailService.Other)); var book = BookIn(profile, a, b);
        suite.Check(Together.Applies(book), "two accounts go together"); suite.Check(!Together.Applies(BookIn(suite.Folder("single"), a)), "one account stays as it is");
        foreach (var (who, words) in new[] { (a, "from work"), (b, "from home") })
        {
            string root = book.FolderOf(who.Id); foreach (var d in new[] { "index", "service", "outbox", "typing", "events" }) { Directory.CreateDirectory(Path.Combine(root, d)); File.WriteAllText(Path.Combine(root, d, "kept.txt"), who.Id); }
            using var store = new DraftStore(Path.Combine(root, "drafts"), clock);
            var file = await store.AttachBytesAsync("plan.txt", "text/plain", System.Text.Encoding.UTF8.GetBytes(words), false, null, default);
            await store.SaveAsync(Letter(who.Id, who.Address, "Kept " + words) with { Attachments = [file] }, default);
            await store.SaveAsync(Letter(who.Id, who.Address, "Waiting " + words) with { State = DraftState.Queued }, default);
            await store.SaveSignatureAsync(new("sig-" + who.Id, "Sign " + words, "<p>Sam</p>", [file with { Inline = true, ContentId = "logo" }]), default);
        }
        File.WriteAllText(Path.Combine(book.FolderOf(a.Id), "calendar.json"), "{}"); File.SetLastWriteTimeUtc(Path.Combine(book.FolderOf(b.Id), "index", "kept.txt"), DateTime.UtcNow.AddDays(-3));

        // Something still reads a file of the first account: everything stays where it was.
        using (new FileStream(Path.Combine(book.FolderOf(a.Id), "index", "kept.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Exception? why = null; try { await Together.PrepareAsync(book, clock, default); } catch (Exception ex) { why = ex; }
            suite.Check(why is MailException { Message: var said } && said.Contains("open it again"), "files in use are said, not half moved", why?.Message);
            suite.Check(Directory.Exists(Path.Combine(book.FolderOf(a.Id), "index")) && Directory.Exists(Path.Combine(book.FolderOf(a.Id), "drafts")) && File.Exists(Path.Combine(book.FolderOf(a.Id), "calendar.json")), "and the account still has all of them");
        }
        await Together.PrepareAsync(book, clock, default); string home = book.Shared;
        suite.Equal(a.Id, File.ReadAllText(Path.Combine(home, "index", "kept.txt")), "the mail of the account used last is moved, not fetched again");
        suite.Check(File.Exists(Path.Combine(home, "calendar.json")) && File.Exists(Path.Combine(home, "typing", "kept.txt")), "with everything else it kept");
        suite.Check(new[] { a, b }.All(x => File.Exists(Path.Combine(book.FolderOf(x.Id), "service", "kept.txt"))), "what a service remembers stays with its account");
        using (var all = new DraftStore(Path.Combine(home, "drafts"), clock))
        {
            var drafts = await all.AllAsync(default); suite.Equal("Kept from home|Kept from work|Waiting from home|Waiting from work", string.Join("|", drafts.Select(d => d.Subject).Order(StringComparer.Ordinal)), "the drafts of both are there");
            var other = drafts.Single(d => d.Subject == "Kept from home"); suite.Equal("from home", System.Text.Encoding.UTF8.GetString(await all.ReadAsync(other.Attachments.Single(), default)), "with their files"); suite.Equal(b.Id, other.Account, "each in its account");
            suite.Equal(DraftState.Queued, drafts.Single(d => d.Subject == "Waiting from work").State, "a message of the moved account goes on waiting as before");
            var held = drafts.Single(d => d.Subject == "Waiting from home"); suite.Check(held.State == DraftState.Failed && held.Problem?.Contains("Sent Items") == true, "one of the other account asks to be looked at, so nothing goes out twice", held.State + ": " + held.Problem);
            var signs = await all.SignaturesAsync(default); suite.Equal(2, signs.Count, "both signatures are there"); suite.Check(signs.All(s => s.Images.Count == 1) && System.Text.Encoding.UTF8.GetString(await all.ReadAsync(signs.Single(s => s.Name == "Sign from home").Images[0], default)) == "from home", "with their pictures");
        }
        suite.Check(File.Exists(Path.Combine(home, "events", "kept.txt")) && !Directory.Exists(Path.Combine(book.FolderOf(b.Id), "index")), "the second copy of the mail is gone"); suite.Check(Directory.GetDirectories(book.FolderOf(b.Id), "drafts.moved-*").Length == 1, "its old drafts are kept beside it");
        await Together.PrepareAsync(book, clock, default); using (var all = new DraftStore(Path.Combine(home, "drafts"), clock)) suite.Equal(4, (await all.AllAsync(default)).Count, "doing it again adds nothing");
        // What else is kept of a person: drafts of events, what the directory said of them, and the words they use.
        foreach (var who in new[] { a, b }) { var e = new CalendarEvent { Account = who.Id, Id = "", Uid = who.Id, Title = "Plan" }; string file = Path.Combine(home, "events", Guid.NewGuid().ToString("N")); File.WriteAllText(file + ".draft.json", System.Text.Json.JsonSerializer.Serialize(new UnsavedEvent(e, e, default, "", "", DateTimeOffset.Now))); Directory.CreateDirectory(file); }
        File.WriteAllText(Path.Combine(home, "company-details.json"), "{}"); string typed = Path.Combine(home, "typing"); await PhraseBook.RestAsync(typed, clock.GetUtcNow());
        long Number(string sql) { using var file = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(typed, "words.db")};Pooling=False"); file.Open(); using var c = file.CreateCommand(); c.CommandText = sql; return Convert.ToInt64(c.ExecuteScalar() ?? 0L); }
        Number("INSERT INTO word(id, text, n) VALUES(3, 'secretly', 1); SELECT 0");
        await Together.RemoveAsync(book, b.Id, clock);
        suite.Check(Directory.GetFiles(Path.Combine(home, "events"), "*.json").Length == 1 && Directory.GetDirectories(Path.Combine(home, "events")).Length == 1 && File.ReadAllText(Directory.GetFiles(Path.Combine(home, "events"), "*.json")[0]).Contains(a.Id), "removing an account takes its drafts of events, and only those");
        suite.Check(!File.Exists(Path.Combine(home, "company-details.json")), "and what the company directory said of the person"); suite.Check(Number("SELECT count(*) FROM word WHERE id > 2") == 0 && Number("SELECT count(*) FROM gap") == 1, "and the words learned, while what wasn't to be learned stays so");
        using (var all = new DraftStore(Path.Combine(home, "drafts"), clock)) suite.Check((await all.AllAsync(default)).All(d => d.Account == a.Id), "removing an account takes its drafts and leaves the others");
        suite.Check(!Directory.Exists(book.FolderOf(b.Id)) && Together.Applies(book), "and its folder"); await Together.RemoveAsync(book, a.Id, clock); suite.Check(!Directory.Exists(home) && !Together.Applies(book), "with the last one everything is gone");
    }

    /// <summary>The PC was switched off in the middle of it.</summary>
    static async Task InterruptedAsync(Suite suite)
    {
        string profile = suite.Folder("interrupted"); var (a, b) = (Entry(Work, MailService.Other), Entry(Home, MailService.Other)); var book = BookIn(profile, a, b); string part = book.Shared + ".new";
        Directory.CreateDirectory(Path.Combine(part, "index")); File.WriteAllText(Path.Combine(part, "index", "kept.txt"), "mail"); File.WriteAllText(Path.Combine(part, "from.txt"), a.Id);
        using (var store = new DraftStore(Path.Combine(book.FolderOf(a.Id), "drafts"), TimeProvider.System)) await store.SaveAsync(Letter(a.Id, a.Address, "Not moved yet"), default);
        await Together.PrepareAsync(book, TimeProvider.System, default);
        using var all = new DraftStore(Path.Combine(book.Shared, "drafts"), TimeProvider.System);
        suite.Check(File.ReadAllText(Path.Combine(book.Shared, "index", "kept.txt")) == "mail" && (await all.AllAsync(default)).Single().Subject == "Not moved yet" && !Directory.Exists(part) && !File.Exists(Path.Combine(book.Shared, "from.txt")), "an interrupted move goes on where it stopped");
    }

    static async Task JoinedAsync(Suite suite)
    {
        string Picture(string name) => Path.Combine(suite.Evidence, "together-" + name + ".png"); string profile = suite.Folder("joined"), lent = suite.Folder("lent"); Lent.Sent.Clear(); Lent.Whole.Clear();
        AccountSetup.Provider = (box, _, clock) => box.Address.Address == Work ? Lent.For(box, clock, lent, Mail.Sam) : Lent.For(box, clock, lent, "sam@letterbox.example", plain: true);
        Dialog.Answer = (_, _) => 0; string first, second;
        await using (var w = await World.OpenAsync(suite, "joined", profile, p => p.Theme = "Light"))
        {
            var (main, desk) = (w.Main, w.Desk); AccountSetup.Probe = (_, _) => Task.FromResult<string?>(null); var setup = new AccountSetup(desk);
            Task<MailAccount> AddAsync(string address) { var usual = MailServices.Servers(address, MailService.Other); return setup.PasswordAsync(MailService.Other, address, "Sam Haddad", address, "pw", usual.Incoming, usual.Outgoing, null, default); }

            // ---- One account, as before 0.7.0 ----
            var a = await AddAsync(Work); first = a.Id; await main.SwitchAsync(Workspace.KindOf(a.Id)); await main.Ready; await w.IndexedAsync();
            suite.Equal(Workspace.KindOf(a.Id), desk.Work.Kind, "one account opens alone"); suite.Check(!main.Accounts.IsVisible, "without a strip"); int mail = main.Rows.Count;
            var kept = await desk.Work.Drafts.SaveAsync(Letter(a.Id, Work, "Budget for March"), default); await desk.Work.Drafts.SaveSignatureAsync(new("own", "Mine", "<p>Sam</p>", []), default);
            desk.Pref.Signatures[Workspace.KindOf(a.Id) + "|" + a.Id] = new("own", "own"); desk.Pref.Favourites[Workspace.KindOf(a.Id)] = ["x"]; desk.SavePreferences();

            // ---- The second one ----
            var b = await AddAsync(Home); second = b.Id; await main.SwitchAsync(Workspace.KindOf(b.Id)); await main.Ready; await w.IndexedAsync(); await World.SettleAsync(500); var work = desk.Work;
            suite.Equal(Workspace.Together, work.Kind, "with a second account both are open together"); suite.Equal(Workspace.Together, desk.Pref.Mailbox, "and so is the next start"); suite.Equal("2 accounts", work.Title, "the title counts them");
            suite.Equal(1, Lent.Whole.GetValueOrDefault(Work), "the first account's mail isn't fetched from the beginning again"); suite.Check(main.Accounts.IsVisible && main.Accounts.Cells.Count() >= 3, "the strip appears");
            suite.Check(main.Viewed == b.Id && main.Rows.Count > 5 && main.Rows.All(r => r.Key.Account == b.Id), "the new account is the one shown", $"{main.Viewed == b.Id}, {main.Rows.Count}"); await World.ShotAsync(main, Picture("second-light"));
            await main.ChooseAccountAsync(null); await World.SettleAsync(500); suite.Check(main.Rows.Count > mail && main.Rows.Select(r => r.Key.Account).ToHashSet().SetEquals([a.Id, b.Id]), "All shows the mail of both", $"{mail}, then {main.Rows.Count}"); await World.ShotAsync(main, Picture("all-light"));
            suite.Check((await work.Drafts.AllAsync(default)).Any(d => d.Id == kept.Id) && (await work.Drafts.SignaturesAsync(default)).Any(s => s.Id == "own"), "drafts and signatures of the first are still there");
            suite.Check(desk.Pref.Signatures.TryGetValue(Workspace.Together + "|" + a.Id, out var sign) && sign.New == "own" && desk.Pref.Favourites[Workspace.Together].Contains("x") && !desk.Pref.Favourites.ContainsKey(Workspace.KindOf(a.Id)), "and the choices made for it");
            suite.Check(work.Mailbox.Accounts.Select(x => x.Name).Order().SequenceEqual([Home, Work]), "two accounts with one name are told apart by their address");

            // ---- What each of them can do ----
            suite.Check(desk.Obstacle(Capability.Rules, a.Id) == null && desk.Obstacle(Capability.Rules, b.Id) != null && desk.Obstacle(Capability.Rules) == null, "rules are offered where a service has them");
            var book = CalendarBook.For(desk); suite.Check(book.Accounts.Single().Id == a.Id, "the calendar holds the account that has one"); suite.Equal(a.Id, book.Accounts[0].Id, "and new events go there");
            var p = await w.OpenPreferencesAsync(Preferences.Accounts); await World.SettleAsync(300); var pick = World.ById<ComboBox>(p, "Mailbox.Name"); suite.Equal(2, pick.Items.Count, "Preferences tells for each account what it can do");
            int Can() => World.All<System.Windows.Controls.WrapPanel>(p).First(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == "Mailbox.Can").Children.Count; pick.SelectedIndex = 0; await World.SettleAsync(100); int more = Can(); World.Shot(p, Picture("accounts-light")); World.ById<ComboBox>(p, "Mailbox.Name").SelectedIndex = 1; await World.SettleAsync(100); suite.Check(Can() < more, "one that offers less says so", $"{more} and {Can()}");
            await p.PageAsync(Preferences.Rules); await World.SettleAsync(300); suite.Check(!World.All<ComboBox>(p).Any(c => c.IsVisible && c.Items.Count == 2), "the Rules page has no choice where only one account keeps rules"); World.Shot(p, Picture("rules-light")); p.Close(); await World.SettleAsync(100);

            // ---- One of them wants a new sign-in ----
            Lent.Say(Connection.SignInRequired, Home); var again = World.ById<Button>(main, "Status.SignIn");
            suite.Check(await World.SoonAsync(() => again.IsVisible && main.SyncText.Contains(Home)), "the status bar names the account that wants a sign-in", main.SyncText); await World.ShotAsync(main, Picture("again-light"));
            var one = await work.Drafts.SaveAsync(Letter(b.Id, Home, "From home"), default); var two = await work.Drafts.SaveAsync(Letter(a.Id, Work, "From work"), default);
            await work.Outbox.QueueAsync(one.Id, TimeSpan.Zero, default); await work.Outbox.QueueAsync(two.Id, TimeSpan.Zero, default);
            suite.Check(await World.SoonAsync(() => { lock (Lent.Sent) return Lent.Sent.Count == 1; }) && Lent.Sent[0].Box == Work, "mail from the other account still goes out", string.Join(",", Lent.Sent.Select(s => s.Box)));
            var row = main.Rows.First(r => r.Key.Account == a.Id && r.Header.Unread); await desk.SetUnreadAsync([row.Row], false); await World.SettleAsync(500); suite.Check(!row.Header.Unread && Lent.ServiceOf(lent, Work).Inspect(Mail.Sam).Single(i => i.Key.Id == row.Key.Id) is { Unread: false }, "and changes in it still arrive");
            Lent.Say(null, Home); await World.UntilAsync(() => { lock (Lent.Sent) return Lent.Sent.Count == 2; }, "the waiting message", 20); suite.Check(Lent.Sent.Count(s => s.Box == Home) == 1 && await World.SoonAsync(() => !again.IsVisible), "after the sign-in the waiting message goes out, once, from its own account");
        }

        // ---- After a restart ----
        await using (var w = await World.OpenAsync(suite, "joined", profile, p => p.Theme = "Dark"))
        {
            var (main, desk) = (w.Main, w.Desk); await main.SwitchAsync(Workspace.KindOf(first)); await main.Ready; await w.IndexedAsync(); await World.SettleAsync(400);
            suite.Check(desk.Work.Kind == Workspace.Together && main.Viewed == first && main.Rows.Count > 0 && main.Rows.All(r => r.Key.Account == first), "after a restart both are there, and choosing one shows it"); suite.Equal(1, Lent.Whole.GetValueOrDefault(Home), "without fetching everything again"); await World.ShotAsync(main, Picture("first-dark"));

            // ---- Removing one ----
            var p = await w.OpenPreferencesAsync(Preferences.Accounts); await World.SettleAsync(200); await p.RemoveAsync(desk.Accounts.Find(second)!); await main.Ready; await World.SettleAsync(500);
            suite.Check(desk.Work.Mailbox.Accounts.Single().Id == first && desk.Work.Title == Work && main.Rows.Count > 0 && main.Rows.All(r => r.Key.Account == first), "removing one leaves the other, with its mail"); suite.Check(!main.Accounts.IsVisible && main.Viewed == null, "the strip goes with it");
            suite.Check((await desk.Work.Mailbox.ListAsync(ListScope.Latest, BoxFilter.All, default)).Rows.All(r => r.Key.Account == first) && (await desk.Work.Drafts.AllAsync(default)).All(d => d.Account == first), "nothing of the removed account is left"); suite.Check((await desk.Work.Drafts.AllAsync(default)).Any(d => d.Subject == "Budget for March"), "and nothing of the other is lost"); World.Shot(p, Picture("one-dark"));
            await p.RemoveAsync(desk.Accounts.Find(first)!); await main.Ready; await World.SettleAsync(400); suite.Check(desk.Work.Kind == Workspace.Practice && desk.Accounts.All.Count == 0 && !Directory.Exists(desk.Accounts.Shared), "without an account the practice mailbox is open again", desk.Work.Kind); p.Close();
        }
    }
}
/// <summary>Whether practice mailboxes that are made now have the personal account in them.</summary>
static class PracticeWorldSwitch { public static bool Personal { set => Correspo.Controlled.PracticeWorld.WithPersonal = value; } }
