using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Correspo.Shell;
using Correspo.SignIn;

namespace Correspo.Verify;

/// <summary>The mail services that are known by name: the list, the page of each, what an address changes, and what is handed on to sign in. Nothing here reaches a service.</summary>
sealed class ServicePageChecks : IChecks
{
    public string Area => "Choosing a service";
    public int Minimum => 70;
    public int Order => 64;

    public async Task RunAsync(Suite suite)
    {
        foreach (string look in new[] { "Light", "Dark" })
        {
            await using var w = await World.OpenAsync(suite, "services-" + look, prefs: p => p.Theme = look); var window = new SignInWindow(w.Main); window.Show(); await World.SettleAsync(150);
            string tone = look.ToLowerInvariant(), before = look == "Light" ? "" : "in the dark, ";
            await PagesAsync(suite.Evidence, window, w.Main, id => World.ById<Button>(window.View, id), async name => { await World.SettleAsync(80); await World.ShotAsync(window, Path.Combine(suite.Evidence, $"service-{name}-{tone}.png")); }, (ok, what) => suite.Check(ok, before + what), (want, got, what) => suite.Equal(want, got, before + what));
            window.Close();
            // In Preferences each account has the mark of its service, also one from before services had names.
            foreach (var (address, id) in new[] { ("sam@northline.example", "microsoft365"), ("sam@studio.example", "proton"), ("sam@icloud.example", "icloud"), ("sam@yahoo.example", "yahoo"), ("sam@cove.example", null) }) w.Desk.Accounts.Keep(new MailAccount(AccountBook.NewId(), id == "microsoft365" ? MailService.Microsoft : MailService.Other, address, "Sam", address, false) { Brand = id }, null, "pw");
            var p = await w.OpenPreferencesAsync(Preferences.Accounts); await World.SettleAsync(250); World.Shot(p, Path.Combine(suite.Evidence, $"service-accounts-{tone}.png")); p.Close();
            suite.Equal("Proton, AOL, GMX, Studio", string.Join(", ", new[] { "protonmail.com", "aol.com", "gmx.net", "studio.example" }.Select(d => AccountFace.Short(new("a", "", new("Sam", "sam@" + d), [])))), before + "beside each other they go by the service's name");
        }
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    static async Task PagesAsync(string evidence, SignInWindow window, MainWindow main, Func<string, Button> at, Func<string, Task> look, Action<bool, string> check, Action<object?, object?, string> same)
    {
        var s = window.View;
        string Words() => string.Join(" ", World.All<TextBlock>(s).Where(t => t.IsVisible).Select(t => t.Text)); string Said(string id) => World.ById<TextBox>(s, id).Text; void Type(string id, string text) => World.ById<TextBox>(s, id).Text = text; string Title() => World.ById<TextBlock>(s, "SignIn.Title").Text;
        static string Id(KnownService k) => k == KnownServices.Microsoft365 ? "SignIn.Microsoft" : k == KnownServices.Gmail ? "SignIn.Google" : "SignIn.At." + k.Id; List<Uri> opened = []; AccountSetup.Browser = opened.Add; List<string> all = [];
        try
        {
            check(!at("SignIn.At.zoho").IsVisible && at("SignIn.At.yahoo").IsVisible, "the usual services stand in the list, and the others behind one line"); World.Click(at("SignIn.More")); await World.SettleAsync(80); check(KnownServices.Others.All(k => at(Id(k)).IsVisible) && at("SignIn.More").IsVisible, "which opens in its place"); await look("more"); all.Add(Words());
            foreach (var k in KnownServices.First.Concat(KnownServices.Others).Where(k => k.Kind != MailService.Microsoft))
            {
                World.Click(at(Id(k))); await World.SettleAsync(40); all.Add(Words()); opened.Clear(); var links = World.All<Button>(s).Where(b => k.Steps.Append(k.More).Any(l => l?.Label != null && l.Label == AutomationProperties.GetName(b))).ToList(); links.ForEach(b => World.Click(b));
                check(s.Step == "password" && Title() == "Sign in to " + k.Name && Words().Contains(k.Lead) && k.Steps.All(l => Words().Contains(l.Text)) && opened.Select(o => o.OriginalString).SequenceEqual(k.Steps.Append(k.More).Where(l => l?.Link != null).Select(l => l!.Link)), $"{k.Name} has a page that says what to do and opens {k.Name}'s own page");
                if (k.Id is "gmail" or "yahoo" or "icloud" or "proton" or "gmx" or "zoho" or "posteo") await look(k.Id);
                World.Click(at("SignIn.Back"));
            }
            check(at("SignIn.At.zoho").IsVisible, "somebody who comes back finds the list as it was"); World.Click(at("SignIn.More")); check(!at("SignIn.At.zoho").IsVisible, "and can close it again");
            check(!all.Any(w => w.Contains("Google’s own page") || w.Contains("Sign in with Google") || w.Contains("Google doesn’t know")), "Google's own sign-in is mentioned nowhere while it is switched off");

            // Outlook.com and Hotmail take a registration of their own, because Microsoft keeps private accounts apart.
            World.Click(at("SignIn.At.outlook.com")); same("register", s.Step, "Outlook.com first needs a registration"); check(Words().Contains("Personal accounts only") && !World.All<TextBox>(s).Any(t => t.IsVisible && AutomationProperties.GetAutomationId(t) == "SignIn.Second"), "of the kind for private accounts, with one ID"); await look("outlook-register");
            Type("SignIn.Client", "half"); World.Click(at("SignIn.Go")); check(s.ProblemText.Contains("36"), "half an ID is noticed"); Type("SignIn.Client", "00000000-0000-0000-0000-000000000003"); World.Click(at("SignIn.Go")); check(s.Step == "microsoft" && Title() == "Sign in to Outlook.com" && main.Desk.Registrations.For(MailService.Microsoft) == null && main.Desk.Registrations.For(MailService.Microsoft, true) is { Tenant: "consumers" }, "and then its own page signs in"); await look("outlook");

            // An address knows better than the page it is typed on.
            World.Click(at("SignIn.Back")); World.Click(at("SignIn.Other")); await World.SettleAsync(60); World.ById<TextBox>(s, "SignIn.Address").Focus(); Type("SignIn.Address", "sam@yahoo.co.uk"); Type("SignIn.Name", "Sam"); World.ById<TextBox>(s, "SignIn.Name").Focus(); check(await World.SoonAsync(() => Title() == "Sign in to Yahoo"), "a Yahoo address on another page leads to Yahoo's page as soon as one goes on");
            check(Said("SignIn.Address") == "sam@yahoo.co.uk" && Said("SignIn.Name") == "Sam" && World.ById<TextBlock>(s, "SignIn.Moved").Text == "This address is with Yahoo." && World.ById<TextBox>(s, "SignIn.In.Host").Text == "imap.mail.yahoo.com", "with what was typed, and with the right servers"); await look("moved");
            Type("SignIn.Address", "sam@hotmail.com"); World.Click(at("SignIn.Go")); check(s.Step == "microsoft" && Said("SignIn.Address") == "sam@hotmail.com", "a Hotmail address leads to Microsoft's page"); World.Click(at("SignIn.Back"));
            World.Click(at("SignIn.Microsoft")); World.Click(at("SignIn.Back")); World.Click(at("SignIn.Other")); foreach (var (address, name) in new[] { ("sam@tutanota.com", "Tuta"), ("sam@hey.com", "HEY") }) { Type("SignIn.Address", address); World.Click(at("SignIn.Go")); check(s.Step == "password" && s.ProblemText.StartsWith(name + " doesn’t let other mail programs in"), name + " can't be added, and that is said before anything is tried"); }
            await look("closed"); Type("SignIn.Address", "sam@gmail.com"); World.ById<PasswordBox>(s, "SignIn.Password").Password = "normal"; World.Click(at("SignIn.Go")); check(Title() == "Sign in to Gmail" && World.ById<PasswordBox>(s, "SignIn.Password").Password == "", "a Gmail address leads to the app password, and the normal password goes nowhere"); World.Click(at("SignIn.Back"));
            World.Click(at("SignIn.At.icloud")); Type("SignIn.Address", "sam@cove.example"); World.Click(at("SignIn.Go")); check(s.ProblemText.Contains("ends in icloud.com"), "iCloud asks for the address it knows"); World.Click(at("SignIn.Back"));

            // Each service signs in with the name and the servers it wants.
            MailAccount? tried = null; string word = ""; AccountSetup.Probe = async (a, key) => { (tried, word) = (a, (await key.GetAsync(false, default)).Secret); return "Not today."; };
            async Task<string> Try(string id, string address, string secret, Action? more = null)
            {
                if (!at(id).IsVisible) World.Click(at("SignIn.More")); World.Click(at(id)); Type("SignIn.Address", address); Type("SignIn.Name", "Sam"); World.ById<PasswordBox>(s, "SignIn.Password").Password = secret; more?.Invoke(); tried = null; World.Click(at("SignIn.Go")); await World.SoonAsync(() => s.ProblemText == "Not today."); World.Click(at("SignIn.Back"));
                return tried == null ? "" : $"{tried.Brand} {tried.User} {word} {tried.Incoming!.Host}:{tried.Incoming.Port} {tried.Outgoing!.Host}:{tried.Outgoing.Port} {tried.Outgoing.User}".Trim();
            }
            same("icloud sam ab-cd imap.mail.me.com:993 smtp.mail.me.com:587 sam@me.com", await Try("SignIn.At.icloud", "sam@me.com", " ab-cd "), "iCloud"); same("yahoo sam@yahoo.com abcdefgh imap.mail.yahoo.com:993 smtp.mail.yahoo.com:465", await Try("SignIn.At.yahoo", "sam@yahoo.com", "abcd efgh"), "Yahoo");
            same("proton sam@cove.example br 127.0.0.1:1143 127.0.0.1:1025", await Try("SignIn.At.proton", "sam@cove.example", "br"), "Proton Mail with a domain of one's own"); same("zoho sam@cove.example two words imappro.zoho.eu:993 smtppro.zoho.eu:465", await Try("SignIn.At.zoho", "sam@cove.example", "two words", () => World.ById<ComboBox>(s, "SignIn.Place").SelectedIndex = 1), "Zoho in Europe, with a password that has a gap");
            same("web.de sam pw imap.web.de:993 smtp.web.de:587", await Try("SignIn.At.web.de", "sam@web.de", "pw"), "WEB.DE"); same("proton sam@pm.me br 127.0.0.1:1144 127.0.0.1:1025", await Try("SignIn.At.proton", "sam@pm.me", "br", () => { Type("SignIn.In.Host", "localhost"); Type("SignIn.In.Port", "1144"); }), "Bridge on another port, by the name of this PC");
            check(main.Desk.Accounts.All.Count == 0, "and none of them became an account"); World.Click(at("SignIn.More"));

            // A Gmail account from before, signed in on Google's page, moves to an app password when it has to sign in again.
            var ask = new SignInWindow(main, new MailAccount(AccountBook.NewId(), MailService.Google, "someone@gmail.example", "Someone", "someone@gmail.example", true)); ask.Show(); await World.SettleAsync(150); check(ask.View.Step == "password" && ask.Text().Contains("now signs in to Gmail with an app password") && ask.Text().Contains("stay as they are") && !ask.Text().Contains("Sign in with Google"), "an account that used Google's page is told how it goes on"); ask.Close();
            // The window for adding an account, as small as it gets.
            var small = new SignInWindow(main) { Width = 460, Height = 420 }; small.Show(); await World.SettleAsync(150); var row = World.ById<Button>(small, "SignIn.At.proton"); check(row.TranslatePoint(new(row.ActualWidth, 0), small).X <= small.ActualWidth - 8, "in the smallest window the list still fits its width"); string tone = main.Desk.Pref.Theme.ToLowerInvariant(); await World.ShotAsync(small, Path.Combine(evidence, $"service-window-small-{tone}.png"));
            World.Click(row); await World.SettleAsync(80); await World.ShotAsync(small, Path.Combine(evidence, $"service-window-proton-{tone}.png")); small.Close();
        }
        finally { AccountSetup.Browser = null; AccountSetup.Probe = null; main.Desk.Registrations.Save(MailService.Microsoft, null, true); }
    }
}
