using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;
using Correspo.SignIn;

namespace Correspo.Verify;

/// <summary>Accounts in the window: added, opened, signed in again, given other addresses and removed. The mail services are stand-ins on this PC.</summary>
sealed class AccountChecks : IChecks
{
    public string Area => "Accounts";
    public int Minimum => 40;
    public int Order => 65;

    public async Task RunAsync(Suite suite)
    {
        string Picture(string name) => Path.Combine(suite.Evidence, "accounts-" + name + ".png"); string profile = suite.Folder("accounts"), lent = suite.Folder("lent");
        await using var w = await World.OpenAsync(suite, "accounts", profile, p => p.Theme = "Light"); var main = w.Main; var desk = w.Desk;
        AccountSetup.Provider = (box, _, clock) => Lent.For(box, clock, lent);
        Func<string, string[], int>? asked = null; Dialog.Answer = (text, options) => asked?.Invoke(text, options) ?? 0;
        try
        {
            var p = await w.OpenPreferencesAsync(Preferences.Accounts); await World.SettleAsync(250);
            suite.Equal(0, desk.Accounts.All.Count, "a new PC has no account"); suite.Check(p.Pages.First() == "Accounts", "Accounts is the first page of Preferences"); suite.Equal("Practice mailbox", World.ById<TextBlock>(p, "Mailbox.Name").Text, "the practice mailbox is open"); World.Shot(p, Picture("none-light"));

            // ---- One account with a password ----
            World.Click(World.ById<Button>(p, "Accounts.Add")); await World.SettleAsync(200); var s = Application.Current.Windows.OfType<SignInWindow>().Single(); suite.Equal("choose", s.View.Step, "Add account asks which mail it is"); suite.Check(!World.All<Button>(s).Any(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "SignIn.Practice"), "and doesn't offer the practice mailbox as an account"); World.Shot(s, Picture("add-light"));
            World.Click(World.ById<Button>(s, "SignIn.Google")); await World.SettleAsync(80); string given = ""; AccountSetup.Probe = async (a, key) => { given = (await key.GetAsync(false, default)).Secret; return null; };
            World.ById<TextBox>(s, "SignIn.Address").Text = "sam.example@gmail.com"; World.ById<TextBox>(s, "SignIn.Name").Text = "Sam Example"; World.ById<PasswordBox>(s, "SignIn.Password").Password = "abcd efgh ijkl mnop"; World.Click(World.ById<Button>(s, "SignIn.Go"));
            await World.UntilAsync(() => desk.Work.Kind != Workspace.Practice, "the new account", 60); await main.Ready; await World.SettleAsync(400); suite.Equal("abcdefghijklmnop", given, "the gaps of an app password are left out"); suite.Check(!s.IsVisible, "the sign-in window has done its work");
            var first = desk.Accounts.All.Single(); suite.Equal(Workspace.KindOf(first.Id), desk.Work.Kind, "the new account is open"); suite.Equal("sam.example@gmail.com", desk.Work.Title, "under its address"); suite.Equal(Workspace.KindOf(first.Id), desk.Pref.Mailbox, "and is the one the next start opens"); suite.Check(await World.SoonAsync(() => main.Rows.Count > 0), "with its mail in the list");
            suite.Check(Directory.Exists(desk.Accounts.FolderOf(first.Id)) && File.Exists(Path.Combine(profile, "practice", "practice.db")) | Directory.GetFiles(Path.Combine(profile, "practice")).Length > 0, "its copy has a folder of its own, beside the practice mailbox");
            string files = string.Concat(Directory.GetFiles(Path.Combine(profile, "accounts"), "*", SearchOption.TopDirectoryOnly).Select(f => File.ReadAllText(f, System.Text.Encoding.Latin1))); suite.Check(!files.Contains("abcdefghijklmnop", StringComparison.Ordinal), "the password is nowhere in plain text");

            // ---- The service asks for a new sign-in ----
            var again = World.ById<Button>(main, "Status.SignIn"); suite.Check(!again.IsVisible, "nothing asks for a sign-in while all is well"); Lent.Say(Connection.SignInRequired);
            suite.Check(await World.SoonAsync(() => again.IsVisible && main.SyncText.Contains("sign in", StringComparison.Ordinal)), "when the service wants one, the status bar says so and offers it", main.SyncText); await World.ShotAsync(main, Picture("again-status-light")); World.Click(again); await World.SettleAsync(250);
            var ask = Application.Current.Windows.OfType<SignInWindow>().SingleOrDefault(); suite.Check(ask != null && World.All<TextBlock>(ask).Any(t => t.IsVisible && t.Text.Contains(first.Address, StringComparison.Ordinal)), "it leads to the sign-in of that account"); ask?.Close(); Lent.Say(null); suite.Check(await World.SoonAsync(() => !again.IsVisible), "and goes once the connection is back");
            desk.Record(new MailException(MailError.Rejected, "About sam.example@gmail.com")); string report = desk.Report();
            suite.Check(report.Contains("Mailbox: Google", StringComparison.Ordinal) && report.Contains(nameof(MailException), StringComparison.Ordinal) && !report.Contains('@') && !report.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase), "a problem report tells versions and errors, and no address or name", report.Length + " characters");

            // ---- Its place in Preferences ----
            p = await w.OpenPreferencesAsync(Preferences.Accounts); await World.SettleAsync(300); suite.Equal("sam.example@gmail.com", World.ById<TextBlock>(p, "Mailbox.Name").Text, "Preferences shows what is open"); Lent.Say(Connection.SignInRequired); suite.Check(await World.SoonAsync(() => World.All<Button>(p).Any(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Accounts.Again." + first.Id)), "an open list notices that a sign-in has ended"); Lent.Say(null);
            suite.Check(await World.SoonAsync(() => World.All<TextBlock>(p).Any(t => t.IsVisible && t.Text == "Open now")), "and that it is back", string.Join(" | ", World.All<TextBlock>(p).Where(t => t.IsVisible).Select(t => t.Text).Take(40))); World.Shot(p, Picture("one-light"));
            World.ById<TextBox>(p, "Accounts.SendAddress").Text = "not an address"; p.Select("Reading"); p.Select(Preferences.Accounts); suite.Equal("not an address", World.ById<TextBox>(p, "Accounts.SendAddress").Text, "what is typed stays while one looks at another page"); World.Click(World.ById<Button>(p, "Accounts.SendAdd")); suite.Check(World.All<TextBlock>(p).Any(t => t.IsVisible && t.Text == "Enter a whole email address."), "a shared address has to be an address");
            World.ById<TextBox>(p, "Accounts.SendAddress").Text = "office@northline.example"; World.ById<TextBox>(p, "Accounts.SendName").Text = "Northline Office"; World.Click(World.ById<Button>(p, "Accounts.SendAdd")); suite.Check(await World.SoonAsync(() => desk.Work.Mailbox.Accounts[0].Identities.Count == 2), "another address to send from is known at once"); suite.Equal("office@northline.example", desk.Accounts.All.Single().Also.Single().Address, "and kept"); p.Height = 1150; await World.SettleAsync(150); World.Shot(p, Picture("shared-light")); p.Height = 760;
            var c = await main.WriteAsync("Shared address"); await World.SettleAsync(300); suite.Check(World.All<FrameworkElement>(c).Any(e => e.IsVisible && System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "Compose.From"), "a new message lets one choose who it is from"); await World.ShotAsync(main, Picture("from-light"));
            World.Click(World.ById<Button>(p, "Accounts.Unsend.office@northline.example")); suite.Check(await World.SoonAsync(() => desk.Work.Mailbox.Accounts[0].Identities.Count == 1), "it can be taken away again");

            // ---- A second one, and between them ----
            AccountSetup.Probe = (_, _) => Task.FromResult<string?>(null); var setup = new AccountSetup(desk); var usual = MailServices.Servers("pat@northline.example", MailService.Other); var second = await setup.PasswordAsync(MailService.Other, "pat@northline.example", "Pat Example", "pat", "pw", usual.Incoming, usual.Outgoing, null, default);
            suite.Equal(2, desk.Accounts.All.Count, "a second account stands beside the first"); await main.SwitchAsync(Workspace.KindOf(second.Id)); await main.Ready; await World.SettleAsync(300); suite.Equal(Workspace.Together, desk.Work.Kind, "and opens beside it"); suite.Equal(2, desk.Work.Mailbox.Accounts.Count, "both at once"); suite.Check(main.Viewed == second.Id && await World.SoonAsync(() => main.Rows.Count > 0 && main.Rows.All(r => r.Key.Account == second.Id)), "with nothing of the first in its list");
            var menu = main.Mailboxes().OfType<MenuItem>().ToList(); suite.Check(menu.Select(m => m.Header as string).SequenceEqual(["All accounts", "sam.example@gmail.com", "pat@northline.example", "Practice mailbox", "Outlook, read-only", "Add account…", "Manage accounts…"]), "the menu in the status bar lists them all"); suite.Check(menu.Single(m => m.IsChecked).Header as string == "pat@northline.example", "with a tick at the open one");
            var same = await setup.PasswordAsync(MailService.Google, "SAM.example@gmail.com", "", "sam.example@gmail.com", "new", usual.Incoming, usual.Outgoing, null, default); suite.Check(same.Id == first.Id && same.Name == "Sam Example" && desk.Accounts.All.Count == 2, "signing in to a known address again renews it and makes no second one");
            string why = ""; try { await setup.PasswordAsync(MailService.Other, "lee@northline.example", "", "lee", "pw", usual.Incoming, usual.Outgoing, second, default); } catch (MailException ex) { why = ex.Message; } suite.Check(why.Contains("pat@northline.example", StringComparison.Ordinal) && desk.Accounts.All.Count == 2, "somebody else's sign-in never takes an account's place");
            AccountSetup.Probe = (_, _) => Task.FromResult<string?>("No."); why = ""; try { await setup.PasswordAsync(MailService.Other, "lee@northline.example", "", "lee", "pw", usual.Incoming, usual.Outgoing, null, default); } catch (MailException ex) { why = ex.Message; } suite.Check(why == "No." && desk.Accounts.All.Count == 2, "a mailbox that refuses becomes no account");

            // ---- The sign-in is lost ----
            desk.Accounts.Vault.Remove(first.Id); p = await w.OpenPreferencesAsync(Preferences.Accounts); p.Select("Reading"); p.Select(Preferences.Accounts); await World.SettleAsync(250); suite.Check(World.ById<Button>(p, "Accounts.Again." + first.Id).IsVisible, "an account without its password asks for a new sign-in"); World.Shot(p, Picture("again-light"));
            World.Click(World.ById<Button>(p, "Accounts.Again." + first.Id)); await World.SettleAsync(200); s = Application.Current.Windows.OfType<SignInWindow>().Single(); suite.Check(s.View.Step == "password" && World.ById<TextBox>(s, "SignIn.Address") is { IsReadOnly: true, Text: "sam.example@gmail.com" }, "for exactly this address"); World.Shot(s, Picture("again-window-light")); s.Close();

            // ---- Removing ----
            int round = 0;
            string folder = desk.Accounts.FolderOf(second.Id), text = ""; asked = (_, _) => 1; Dialog.Asked.Clear(); await Remove(second); suite.Check(desk.Accounts.All.Count == 2 && Directory.Exists(folder), "Cancel removes nothing"); text = Dialog.Asked.LastOrDefault() ?? ""; suite.Check(text.Contains("drafts", StringComparison.OrdinalIgnoreCase), "the question says that drafts go too");
            asked = (_, _) => 0; await Remove(second); suite.Check(await World.SoonAsync(() => !Directory.Exists(folder)), "removing an account removes its copy from this PC"); suite.Equal(1, desk.Accounts.All.Count, "and the account"); suite.Equal("sam.example@gmail.com", desk.Work.Title, "the other account goes on"); suite.Check(desk.Work.Kind == Workspace.Together && desk.Work.Mailbox.Accounts.Single().Id == first.Id && main.Rows.All(r => r.Key.Account == first.Id), "with its own mail and nothing of the removed one"); suite.Check(!desk.Pref.Places.ContainsKey(Workspace.KindOf(second.Id)), "nothing of it stays in the preferences");
            async Task Remove(MailAccount a)
            {
                p = await w.OpenPreferencesAsync(Preferences.Accounts); await World.SettleAsync(100); suite.Check(World.ById<Button>(p, "Accounts.More." + a.Id).IsVisible, "its row has a menu, " + (asked == null ? 0 : ++round)); await p.RemoveAsync(a); await World.SettleAsync(300); await main.Ready;
            }
            // A damaged list is left as it is.
            File.WriteAllText(Path.Combine(profile, "accounts", "accounts.json"), "{ damaged"); p.Select("Reading"); p.Select(Preferences.Accounts); await World.SettleAsync(100); suite.Check(World.All<TextBlock>(p).Any(t => t.IsVisible && t.Text.Contains("can't read its list of accounts", StringComparison.Ordinal)), "a damaged list of accounts is said"); suite.Equal("{ damaged", File.ReadAllText(Path.Combine(profile, "accounts", "accounts.json")), "and never written over");
            p.Close();
        }
        finally { AccountSetup.Provider = null; AccountSetup.Probe = null; Dialog.Answer = null; }
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}
