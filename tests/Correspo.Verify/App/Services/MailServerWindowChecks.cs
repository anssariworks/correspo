using System.IO;
using System.Windows.Controls;
using Correspo.Shell;
using Correspo.SignIn;
using Correspo.Verify.ImapFakes;
using static Correspo.Verify.ServiceSteps;

namespace Correspo.Verify;

/// <summary>The connection to Gmail and other mail servers as it ships, used through the real window.</summary>
sealed class MailServerWindowChecks : IChecks
{
    public string Area => "Mail server in the window";
    public int Minimum => 21;
    public int Order => 67;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "server", prefs: p => p.Theme = "Light"); Dialog.Answer = (_, _) => 0;
        try { await MailServerAsync(suite, w); await BridgeAsync(suite, w); } finally { AccountSetup.Provider = null; Dialog.Answer = null; }
    }

    /// <summary>Proton Mail through its Bridge, from the sign-in page to a mailbox that is open: an encrypted server on this PC with a certificate it made itself.</summary>
    static async Task BridgeAsync(Suite suite, World w)
    {
        var main = w.Main; var desk = w.Desk; using var first = StandIn.SelfSigned(); using var second = StandIn.SelfSigned(); await using var server = new StandIn(new Traits()) { Certificate = first }; string Picture(string name) => Path.Combine(suite.Evidence, "services-" + name + ".png");
        foreach (var old in desk.Accounts.All.ToList()) desk.Accounts.Remove(old.Id);
        var day = DateTimeOffset.UtcNow.AddHours(-1); server.Mail.Deliver("INBOX", StandInStore.Mail("Lena Ortiz <lena@cove.example>", "Mira Chen <mira@studio.example>", "Reef | Behind the bridge", "It arrived.", ImapWorld.Id("bridge"), "", day), day, "", "", 0);
        var window = new SignInWindow(main); window.Show(); T At<T>(string id) where T : System.Windows.FrameworkElement => World.ById<T>(window, id); void Fill(string id, string text) => At<TextBox>(id).Text = text;
        World.Click(At<Button>("SignIn.At.proton")); Fill("SignIn.Address", "mira@studio.example"); Fill("SignIn.Name", "Mira Chen"); World.Click(At<Button>("SignIn.Servers")); suite.Equal("127.0.0.1 1143 1, 127.0.0.1 1025 1", $"{At<TextBox>("SignIn.In.Host").Text} {At<TextBox>("SignIn.In.Port").Text} {At<ComboBox>("SignIn.In.Security").SelectedIndex}, {At<TextBox>("SignIn.Out.Host").Text} {At<TextBox>("SignIn.Out.Port").Text} {At<ComboBox>("SignIn.Out.Security").SelectedIndex}", "Proton's page knows where Bridge is, with STARTTLS");
        Fill("SignIn.In.Port", server.ImapPort.ToString()); Fill("SignIn.Out.Port", server.SmtpPort.ToString()); At<PasswordBox>("SignIn.Password").Password = "my Proton password"; server.Closed = "no such user"; World.Click(At<Button>("SignIn.Go"));
        suite.Check(await Soon(() => window.View.ProblemText.StartsWith("Proton Mail Bridge didn’t let Correspo in", StringComparison.Ordinal), 10) && desk.Accounts.All.Count == 0, "a password that Bridge doesn't know is explained, and nothing is kept", window.View.ProblemText); await World.ShotAsync(window, Picture("proton-refused")); server.Closed = null;
        At<PasswordBox>("SignIn.Password").Password = " correct horse "; server.Password = "correcthorse"; World.Click(At<Button>("SignIn.Go")); suite.Check(await Soon(() => desk.Work.Kind != Workspace.Practice && main.Rows.Any(r => r.Header.Subject == "Reef | Behind the bridge"), 30), "with Bridge's own password the mailbox opens over an encrypted connection"); var account = desk.Accounts.All.Single(); string Print(System.Security.Cryptography.X509Certificates.X509Certificate2 c) => c.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
        suite.Check(account.Brand == "proton" && account.Incoming?.Certificate == Print(first) && account.Outgoing?.Certificate == Print(first), "and Bridge's certificate is remembered with the account");
        var view = await main.WriteAsync("Behind the bridge"); view.To.Add([new("Lena Ortiz", "lena@cove.example")]); await view.Editor.TypeAsync("Hello."); await Send(w, view); suite.Equal(1, server.Deliveries.Count, "an email leaves through it");

        // Something else answers in Bridge's place.
        server.Certificate = second; server.ClearLog(); server.CutAll(); _ = desk.Guard(() => desk.Work.Mailbox.SyncAsync(desk.Work.Life), "Could not check for mail.");
        suite.Check(await Soon(() => desk.Work.Provider.ConnectionOf(account.Id) == Connection.SignInRequired, 20) && server.Said("AUTHENTICATE") == 0, "another certificate in its place stops the connection before the password", desk.Work.Provider.ConnectionOf(account.Id).ToString());
        window = new SignInWindow(main, account); window.Show(); await World.SettleAsync(100); suite.Check(window.View.Step == "password" && window.Text().Contains("Mailbox details"), "signing in again leads to Proton's page"); At<PasswordBox>("SignIn.Password").Password = "correcthorse"; World.Click(At<Button>("SignIn.Go"));
        suite.Check(await Soon(() => !window.IsVisible && desk.Work.Provider.ConnectionOf(account.Id) == Connection.Online, 20) && desk.Accounts.All.Single() is { } renewed && renewed.Id == account.Id && renewed.Incoming?.Certificate == Print(second), "and accepts the new one, in the mailbox that is open", desk.Work.Provider.ConnectionOf(account.Id).ToString());
        await main.SwitchAsync(Workspace.Practice, true); await World.UntilAsync(() => main.Rows.Count > 100, "the practice mailbox");
    }

    static async Task MailServerAsync(Suite suite, World w)
    {
        var main = w.Main; var desk = w.Desk; AccountSetup.Provider = null; string Picture(string name) => Path.Combine(suite.Evidence, "services-" + name + ".png");
        await using var server = new StandIn(new Traits()); var day = DateTimeOffset.UtcNow.AddHours(-3);
        void Post(string subject, string body, int minute, string to = "Mira Chen <mira@cove.example>") => server.Mail.Deliver("INBOX", StandInStore.Mail("Lena Ortiz <lena@cove.example>", to, subject, body, ImapWorld.Id(subject), "", day.AddMinutes(minute)), day.AddMinutes(minute), "", "", 0);
        Post("Reef | Programme", "Please check the programme.", 0, "Mira Chen <mira@cove.example>, Noor Aly <noor@reef.example>"); Post("Reef | Catering", "Lunch for twelve.", 5);

        // ---- Signing in with a password, the way the sign-in page does ----
        ServerAddress incoming = new("127.0.0.1", server.ImapPort, Security.None), outgoing = new("127.0.0.1", server.SmtpPort, Security.None); var setup = new AccountSetup(desk); string why = ""; int accounts = desk.Accounts.All.Count;
        try { await setup.PasswordAsync(MailService.Other, "mira@cove.example", "Mira Chen", "mira@cove.example", "wrong", incoming, outgoing, null, default); } catch (MailException ex) { why = ex.Message; }
        suite.Check(why.Length > 0 && !why.Contains("wrong", StringComparison.Ordinal) && desk.Accounts.All.Count == accounts, "a wrong password is refused by the server and nothing is stored", why);
        // The same address is one account, so this one has another.
        foreach (var old in desk.Accounts.All.ToList()) { await main.SwitchAsync(Workspace.Practice, true); desk.Accounts.Remove(old.Id); }
        var box = await setup.PasswordAsync(MailService.Other, "mira@cove.example", "Mira Chen", "mira@cove.example", "correct horse", incoming, outgoing, null, default); await main.SwitchAsync(Workspace.KindOf(box.Id), true); await main.Ready; await World.UntilAsync(() => main.Rows.Count == 2, "the two emails", 20);
        suite.Equal("mira@cove.example", desk.Work.Title, "a mail account opens under its address"); suite.Equal("Reef | Catering", main.Rows[0].Header.Subject, "with its newest email first"); suite.Check(desk.Work.Can(Capability.Send) && !desk.Work.Can(Capability.Calendar) && !desk.Work.Can(Capability.SendLater), "it sends, and has no calendar and no sending later");

        // The newest was opened by Correspo itself. It counts as read once somebody clicks on it, or reads it for three seconds.
        var catering = main.Row(h => h.Subject == "Reef | Catering", "the catering"); main.Click(catering); await World.UntilAsync(() => main.Reader.Row?.Key == catering.Key && main.Reader.Body.Shown == catering.Key, "the catering on screen"); await World.SettleAsync(300); await main.OpenAsync(main.Row(h => h.Subject == "Reef | Programme", "the programme")); await World.SettleAsync(500); await World.ShotAsync(main, Picture("mail-light")); suite.Check(await World.SoonAsync(() => server.Mail.ByMessageId(ImapWorld.Id("Reef | Catering"))!.Flags.Contains("\\Seen")), "an email that was read counts as read on the server");
        var view = await Press(main, "ReplyAll"); suite.Equal(Who(["lena@cove.example", "noor@reef.example"]), Who(view.To.People.Concat(view.Cc.People).Select(p => p.Address)), "Reply All names everybody but me"); view.Bcc.Add([new("Hidden Reader", "hidden@quiet.example")]); await view.Editor.TypeAsync("All fine."); await Send(w, view);
        suite.Equal(1, server.Deliveries.Count, "it leaves once"); suite.Equal(Who(["lena@cove.example", "noor@reef.example", "hidden@quiet.example"]), Who(server.Deliveries[0].To), "to exactly these people"); suite.Check(!server.Deliveries[0].Text.Contains("hidden@quiet.example", StringComparison.OrdinalIgnoreCase), "and the hidden one is nowhere in the message");
        await main.NavigateAsync(new Place(new ListScope(ScopeKind.Sent))); suite.Check(await Soon(() => main.Rows.Any(r => r.Header.Subject == "RE: Reef | Programme"), 15), "the sent copy is under Sent");
        Post("Reef | Just in", "New one.", 180); await main.NavigateAsync(new Place(ListScope.Latest)); suite.Check(await Soon(() => main.Rows.Any(r => r.Header.Subject == "Reef | Just in"), 40), "new mail appears by itself");
        World.Click(World.ById<Button>(main, "Tab.Calendar")); await World.SettleAsync(500); await World.ShotAsync(main, Picture("mail-calendar-light")); World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(100); suite.Equal(0, server.Problems.Count, "the server met nothing it didn't understand");
        await main.SwitchAsync(Workspace.Practice, true); await World.UntilAsync(() => main.Rows.Count > 100, "the practice mailbox"); suite.Check(main.Rows.All(r => r.Header.Subject != "Reef | Just in"), "the practice mailbox is as it was, without any of this");
    }
}
