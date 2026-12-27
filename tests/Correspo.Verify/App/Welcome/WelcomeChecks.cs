using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using Correspo.SignIn;

namespace Correspo.Verify;

/// <summary>The first start: the introduction, every page of the sign-in, and the way into the practice mailbox.</summary>
sealed class WelcomeChecks : IChecks
{
    public string Area => "Welcome";
    public int Minimum => 58;
    public int Order => 64;

    /// <summary>A program that starts on a PC where it never ran.</summary>
    internal static async Task<(MainWindow Main, Task Start)> FirstAsync(string profile, string theme, double width = 1440, double height = 900, bool motion = false)
    {
        World.Prepare(); var desk = new Desk(profile, new ShiftedClock()); desk.Pref.Theme = theme; desk.Pref.Animations = motion; desk.Pref.Notifications = false; desk.Pref.W = width; desk.Pref.H = height; desk.Pref.HoldSeconds = 0; Palette.Apply(desk.Pref);
        var main = new MainWindow(desk) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = 20, Top = 20 }; main.Show(); var start = main.StartAsync();
        await World.SettleAsync(200); return (main, start);
    }
    static void Close(MainWindow main) { main.Close(); }

    public async Task RunAsync(Suite suite)
    {
        string profile = suite.Folder("first"); string Picture(string name) => Path.Combine(suite.Evidence, "welcome-" + name + ".png");
        var (main, start) = await FirstAsync(profile, "Light"); var v = main.Welcome!;
        suite.Check(v != null, "the first start opens with the introduction"); if (v == null) return;
        suite.Check(!start.IsCompleted && !main.Desk.Connected, "nothing is opened or connected before a mailbox is chosen");
        suite.Check(!World.All<TextBox>(main).Any(t => t.IsVisible), "there is no search field for mail that isn't there");
        suite.Equal("Every subject has its own folder", v.Heading, "it starts with the folders"); suite.Equal(0, v.Step, "at the first of three steps");
        suite.Equal(5, v.Subjects.Items.Count, "with a few folders to try"); suite.Check(!v.Messages.IsVisible, "the list isn't there yet");
        await World.ShotAsync(main, Picture("1-light"));
        double before = v.Pane(2).ActualWidth; v.Subjects.SelectedIndex = 1; await World.SettleAsync(120);
        suite.Equal(1, v.Step, "choosing a folder leads on"); suite.Check(v.Messages.IsVisible && v.Messages.Items.Count == 2, "and its emails arrive beside it"); suite.Equal(before, v.Pane(2).ActualWidth, "nothing moves to make room for them");
        v.Subjects.SelectedIndex = 0; await World.SettleAsync(120); suite.Equal(4, v.Messages.Items.Count, "another folder shows its own"); suite.Equal(1, v.Step, "without leaving the step");
        await World.ShotAsync(main, Picture("2-light"));
        v.Messages.SelectedIndex = 1; await World.SettleAsync(120); suite.Equal(2, v.Step, "choosing an email leads to the third"); suite.Check(v.ReaderText.Contains("Eleven people", StringComparison.Ordinal), "which reads exactly that email");
        v.Messages.SelectedIndex = 0; await World.SettleAsync(120); suite.Check(v.ReaderText.Contains("140 people", StringComparison.Ordinal) && v.Step == 2, "and the next one, for as long as one likes"); suite.Check(!((MessageItem)v.Messages.Items[0]!).Header.Unread, "an email that was opened isn't bold any more");
        await World.ShotAsync(main, Picture("3-light"));
        var back = World.ById<Button>(v, "Welcome.Back"); World.Click(back); suite.Equal(1, v.Step, "Back goes one step back"); World.Click(back); suite.Equal(0, v.Step, "and one more"); suite.Check(!back.IsVisible, "and is gone at the start"); suite.Check(v.Subjects.SelectedIndex < 0 && !v.Messages.IsVisible, "with nothing chosen again");
        World.Click(v.Next); suite.Check(v.Step == 1 && v.Messages.Items.Count > 0 && v.Subjects.SelectedIndex == 0, "Next chooses for those who don't"); World.Click(v.Next); suite.Check(v.Step == 2 && v.ReaderText.Length > 60, "at the third step too");
        World.Click(v.Next); await World.SettleAsync(150); suite.Equal(3, v.Step, "after the third step comes the sign-in"); var s = v.SignIn!; suite.Equal("choose", s.Step, "which asks for the service"); suite.Check(!v.Skip.IsVisible, "there is nothing left to skip");
        await World.ShotAsync(main, Picture("4-light"));
        await SignInPages(suite, main, s, Picture, "light");
        // The practice mailbox is one click away, and the choice is remembered.
        World.Click(World.ById<Button>(s, "SignIn.Practice")); await World.UntilAsync(() => main.Desk.Connected, "the practice mailbox", 60); await start; await main.Ready; await World.SettleAsync(300);
        suite.Equal(Workspace.Practice, main.Desk.Work.Kind, "the practice mailbox opens from here"); suite.Check(main.Welcome == null && main.List.IsVisible, "in the usual window");
        await World.ShotAsync(main, Picture("after"));
        _ = main.IntroduceAsync(); await World.SettleAsync(150); suite.Check(main.Welcome is { Step: 0 } && !main.List.IsVisible, "the introduction can be seen again"); suite.Check(!main.Press(Key.Delete, ModifierKeys.None, MainWindow.PressFrom.List), "and no key reaches the mail behind it");
        var again = main.Welcome!; World.Click(again.Skip); await World.SettleAsync(100); suite.Check(again.Step == 3 && again.Skip.IsVisible, "it ends at the sign-in, with a way back"); World.Click(again.Skip); await World.SettleAsync(150); suite.Check(main.Welcome == null && main.List.IsVisible, "to the mail that was open");
        Close(main); await World.SettleAsync(200);

        var kept = new Desk(profile, new ShiftedClock()); suite.Check(kept.Pref.Welcomed && kept.Pref.Mailbox == Workspace.Practice, "the next start goes straight to the mailbox"); kept.Surface.Dispose();
        // Somebody closes the window instead.
        string second = suite.Folder("second"); (main, start) = await FirstAsync(second, "Dark", motion: true); v = main.Welcome!; await World.ShotAsync(main, Picture("1-dark")); World.Click(v.Next); await World.SettleAsync(700); World.Click(v.Next); await World.SettleAsync(700); await World.ShotAsync(main, Picture("3-dark")); World.Click(v.Next); await World.SettleAsync(200); await World.ShotAsync(main, Picture("4-dark")); await SignInPages(suite, main, v.SignIn!, Picture, "dark");
        Close(main); await World.SoonAsync(() => start.IsCompleted); suite.Check(start.IsCompletedSuccessfully, "closing the window during the introduction simply ends it");
        var then = new Desk(second, new ShiftedClock()); suite.Check(!then.Pref.Welcomed, "and it is there again the next time"); then.Surface.Dispose();
        // A small window, and one with large text.
        (main, start) = await FirstAsync(suite.Folder("small"), "Light", 820, 620); v = main.Welcome!; await World.ShotAsync(main, Picture("1-small")); World.Click(v.Next); World.Click(v.Next); await World.SettleAsync(100); await World.ShotAsync(main, Picture("3-small")); suite.Check(v.Pane(2).ActualWidth > 200, "a small window still shows all three columns"); World.Click(v.Next); await World.SettleAsync(100); await World.ShotAsync(main, Picture("4-small"));
        World.Click(World.ById<Button>(v.SignIn!, "SignIn.Other")); await World.SettleAsync(100); var go = World.ById<Button>(v.SignIn!, "SignIn.Go"); go.BringIntoView(); await World.SettleAsync(100); suite.Check(new Rect(v.RenderSize).Contains(go.TransformToAncestor(v).Transform(new(go.ActualWidth, go.ActualHeight))), "and the button of a long page can be reached"); Close(main); await start;
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    /// <summary>With the switch for Google's page on: Gmail starts with Google's own sign-in, says how to finish it where Google doesn't know Correspo yet, and keeps the app password one step further. Ends on the page of the app password.</summary>
    static async Task GooglePages(string evidence, SignInView s, MainWindow main, Func<string, Button> at, Func<string, Task> look, Action<bool, string> check, Action<object?, object?, string> same)
    {
        string Words() => string.Join(" ", World.All<TextBlock>(s).Where(t => t.IsVisible).Select(t => t.Text)); List<Uri> opened = []; AccountSetup.Browser = opened.Add;
        void Follow(string label) => World.Click(World.All<Button>(s).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == label));
        try
        {
            World.Click(at("SignIn.Google")); same("google", s.Step, "Gmail starts with Google's own sign-in"); check(at("SignIn.Go").Content as string == "Set up Sign in with Google" && Words().Contains("doesn’t know this copy of Correspo yet") && !Words().Contains("16 letters"), "without a registration it says so, and the app password waits behind one line"); await look("google-new");
            World.Click(at("SignIn.Go")); same("register", s.Step, "setting it up has a page of its own"); await look("google-register");
            Follow("Open Google’s page"); Follow("Open the Gmail API"); same("https://console.cloud.google.com/auth/overview/personal https://console.cloud.google.com/apis/library/gmail.googleapis.com", string.Join(" ", opened), "with the pages of Google it needs"); opened.Clear();
            World.Click(at("SignIn.Go")); check(s.ProblemText.Contains(".apps.googleusercontent.com", StringComparison.Ordinal), "an empty client ID is refused in words"); World.ById<TextBox>(s, "SignIn.Client").Text = "practice.apps.googleusercontent.com"; World.Click(at("SignIn.Go")); check(s.ProblemText.Contains("second value", StringComparison.Ordinal), "and so is a missing secret");
            World.ById<TextBox>(s, "SignIn.Second").Text = "practice"; World.Click(at("SignIn.Go")); same("google", s.Step, "both together lead to the sign-in"); check(at("SignIn.Go").Content as string == "Sign in with Google", "which is the main choice now"); await look("google");
            // Google ends the sign-in of an unpublished registration every week. The page for signing in again says how to stop that.
            foreach (bool browser in new[] { true, false })
            {
                var ask = new SignInWindow(main, new MailAccount(AccountBook.NewId(), MailService.Google, "someone@gmail.example", "Someone", "someone@gmail.example", browser)); ask.Show(); await World.SettleAsync(150); string words = ask.Text();
                if (browser) { check(words.Contains("again") && words.Contains("every week") && words.Contains("Publish app"), "signing in again tells why Google may ask every week, and what ends it"); await World.ShotAsync(ask, Path.Combine(evidence, $"welcome-google-again-{main.Desk.Pref.Theme.ToLowerInvariant()}.png")); }
                else { World.Click(World.All<Button>(ask).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Sign in with Google instead")); await World.SettleAsync(80); same("google", ask.View.Step, "an account with an app password can change to Google's own sign-in"); }
                ask.Close();
            }
            main.Desk.Registrations.Save(MailService.Google, null); World.Click(at("SignIn.Back")); World.Click(at("SignIn.Google"));
            World.Click(at("SignIn.AppPassword")); same("password", s.Step, "an app password is the other way"); Follow("Open 2-Step Verification"); Follow("Open Google’s app passwords"); Follow("Read Google’s explanation");
            same("https://myaccount.google.com/signinoptions/two-step-verification https://myaccount.google.com/apppasswords https://support.google.com/accounts/answer/185833", string.Join(" ", opened), "2-Step Verification is a step of its own before it, and Google's reasons are one click away"); await look("gmail");
        }
        finally { AccountSetup.Browser = null; }
    }

    /// <summary>Every page once, with what it says about a mistake. Nothing here reaches a service.</summary>
    static async Task SignInPages(Suite suite, MainWindow main, SignInView s, Func<string, string> picture, string look)
    {
        string tone = look == "light" ? "" : "in the dark, "; void Check(bool ok, string what) => suite.Check(ok, tone + what); void Same(object? want, object? got, string what) => suite.Equal(want, got, tone + what);
        T At<T>(string id) where T : FrameworkElement => World.ById<T>(s, id);
        async Task Look(string name) { await World.SettleAsync(80); await World.ShotAsync(main, picture(name + "-" + look)); }
        World.Click(At<Button>("SignIn.Microsoft")); Same("register", s.Step, "Microsoft first needs to know Correspo"); await Look("register");
        World.Click(At<Button>("SignIn.Go")); Check(s.ProblemText.Length > 0, "an empty registration is refused in words"); At<TextBox>("SignIn.Client").Text = "not an id"; At<TextBox>("SignIn.Second").Text = "00000000-0000-0000-0000-000000000002"; World.Click(At<Button>("SignIn.Go")); Check(s.ProblemText.Contains("36", StringComparison.Ordinal), "so is a wrong one"); await Look("register-wrong");
        At<TextBox>("SignIn.Client").Text = " 00000000-0000-0000-0000-000000000001 "; World.Click(At<Button>("SignIn.Go")); Same("microsoft", s.Step, "a good one leads to the sign-in"); Same("00000000-0000-0000-0000-000000000001", main.Desk.Registrations.For(MailService.Microsoft)?.Client, "and is kept"); await Look("microsoft");
        World.Click(At<Button>("SignIn.Back")); Same("choose", s.Step, "Back leads to the services"); main.Desk.Registrations.Save(MailService.Microsoft, null);
        AccountSetup.GooglePage = true;
        try { await GooglePages(suite.Evidence, s, main, At<Button>, Look, Check, Same); await PasswordPages(suite, main, s, picture, look); } finally { AccountSetup.GooglePage = false; }
    }

    /// <summary>What a page with a password says about a mistake.</summary>
    static async Task PasswordPages(Suite suite, MainWindow main, SignInView s, Func<string, string> picture, string look)
    {
        string tone = look == "light" ? "" : "in the dark, "; void Check(bool ok, string what) => suite.Check(ok, tone + what); void Same(object? want, object? got, string what) => suite.Equal(want, got, tone + what);
        T At<T>(string id) where T : FrameworkElement => World.ById<T>(s, id); async Task Look(string name) { await World.SettleAsync(80); await World.ShotAsync(main, picture(name + "-" + look)); }
        At<TextBox>("SignIn.Address").Text = "someone"; World.Click(At<Button>("SignIn.Go")); Check(s.ProblemText.Contains("whole email address", StringComparison.Ordinal), "half an address is refused"); At<TextBox>("SignIn.Address").Text = "someone@gmail.example"; World.Click(At<Button>("SignIn.Go")); Check(s.ProblemText.Contains("app password", StringComparison.Ordinal), "and so is an empty password");
        World.Click(At<Button>("SignIn.Back")); Same("google", s.Step, "Back leads to Google's own sign-in"); World.Click(At<Button>("SignIn.Back")); World.Click(At<Button>("SignIn.Other")); var servers = At<Button>("SignIn.Servers"); Check(!At<TextBox>("SignIn.In.Host").IsVisible, "the servers stay out of the way"); At<TextBox>("SignIn.Address").Text = "someone@northline.example"; await Look("other");
        World.Click(servers); await World.SettleAsync(60); Check(At<TextBox>("SignIn.In.Host").IsVisible && At<TextBox>("SignIn.In.Host").Text.Contains("northline.example", StringComparison.Ordinal), "and follow the address when they are asked for"); await Look("servers");
        // The first try fails, with the reason, and what was typed is still there.
        AccountSetup.Probe = (_, _) => Task.FromResult<string?>("The server didn’t accept this user name and password."); At<PasswordBox>("SignIn.Password").Password = "wrong"; At<TextBox>("SignIn.Name").Text = "Someone"; World.Click(At<Button>("SignIn.Go"));
        Check(await World.SoonAsync(() => s.ProblemText.Contains("didn’t accept", StringComparison.Ordinal)), "a refused password is said on the page"); Check(s.IsEnabled && At<TextBox>("SignIn.Address").Text == "someone@northline.example" && At<PasswordBox>("SignIn.Password").Password == "wrong" && main.Desk.Accounts.All.Count == 0, "with everything as it was typed, and no account made"); await Look("refused"); AccountSetup.Probe = null;
        World.Click(At<Button>("SignIn.Back")); Same("choose", s.Step, "and Back still works");
    }
}
