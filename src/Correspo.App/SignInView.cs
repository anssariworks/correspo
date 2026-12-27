using System.Windows.Automation;
using Correspo.SignIn;

namespace Correspo.Shell;

/// <summary>
/// The sign-in page. It asks which mail it is, then only for what that service needs. The introduction ends with it, and Preferences opens it in a window of its own.
/// </summary>
sealed class SignInView : DockPanel
{
    const double Column = 440;
    readonly FrameWindow window; readonly Desk desk; readonly AccountSetup setup; readonly MailAccount? again;
    readonly StackPanel page = new();
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    readonly TextBlock problem = Wrapped("", "Problem", Type.Body);
    TextBlock? head;
    CancellationTokenSource? work;
    Action? back;
    internal string Step { get; private set; } = "";
    internal string ProblemText => problem.IsVisible ? problem.Text : "";
    /// <summary>A mailbox was chosen or an account is ready. It names the workspace to open.</summary>
    public event Action<string>? Chosen;

    /// <param name="again">An account that has to sign in once more. Without one the page adds a new account.</param>
    /// <param name="others">Also offer what needs no account: the practice mailbox and classic Outlook.</param>
    public SignInView(FrameWindow window, MailAccount? again = null, bool others = false)
    {
        (this.window, desk, this.again) = (window, window.Desk, again); setup = new(desk); Others = others;
        var room = new Grid { Margin = new(0, 0, Space.X6, 0) }; room.ColumnDefinitions.Add(new() { MaxWidth = Column }); room.Children.Add(page);
        scroll.Content = room; this.DockIn(scroll); this.Named(again == null ? "Add your mailbox" : "Sign in again").Id("SignIn");
        problem.Id("SignIn.Problem"); AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);
        Unloaded += (_, _) => work?.Cancel();
        if (again == null) Choose(); else Begin(KnownServices.Of(again));
    }
    bool Others { get; }
    /// <summary>One step back. False on the first page.</summary>
    public bool Back() { if (back == null) return false; work?.Cancel(); back(); return true; }

    // ---- The pages ---------------------------------------------------------------------------------------------------

    void Choose()
    {
        Start("choose", "Which mail do you use?", null, null);
        var list = List("Field"); foreach (var s in KnownServices.First) Pick(s, list);
        var rest = new StackPanel(); rest.Show(unfolded); TextBlock sign = Symbol(unfolded ? Icons.ChevronUp : Icons.ChevronDown, "Sub", 12); Button more = null!;
        more = Pick("More services", "AOL, GMX, Zoho and others", Symbol(Icons.More, "Sub", 20), () => { unfolded = !unfolded; rest.Show(unfolded); sign.Text = unfolded ? Icons.ChevronUp : Icons.ChevronDown; Tell(); if (unfolded) Dispatcher.InvokeAsync(rest.BringIntoView, DispatcherPriority.Loaded); }, "SignIn.More", list, sign);
        void Tell() => AutomationProperties.SetItemStatus(more, unfolded ? "Expanded" : "Collapsed");
        Tell(); list.Children.Add(rest); foreach (var s in KnownServices.Others) Pick(s, rest);
        Pick("Another mail service", "Such as your own domain", Symbol(Icons.Mail, "Sub", 20), () => Begin(null), "SignIn.Other", list);
        if (!Others) return;
        Put(LabelText("No account needed", "Sub", Type.Secondary), Space.X5); var free = List(null, Space.X1);
        Pick("Practice mailbox", "Made-up mail, nothing is sent", Symbol(Icons.Play, "Sub", 20), () => Chosen?.Invoke(Workspace.Practice), "SignIn.Practice", free);
        if (Outlook.Value) Pick("Classic Outlook on this PC", "Read-only", Symbol(Icons.Read, "Sub", 20), () => Chosen?.Invoke(Workspace.Outlook), "SignIn.Outlook", free);
    }
    /// <summary>"More services" stays as it was for somebody who looks at one of them and comes back.</summary>
    bool unfolded;
    static readonly Lazy<bool> Outlook = new(() => { try { return Correspo.Live.OutlookProvider.Check().Installed; } catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { return false; } });

    /// <param name="service">Null for a service that Correspo doesn't know by name.</param>
    /// <param name="typed">An address and a name that were typed on another page.</param>
    void Begin(KnownService? service, string typed = "", string called = "")
    {
        if (service?.Kind == MailService.Microsoft || service?.Kind == MailService.Google && AccountSetup.GooglePage && again is not { Browser: false }) Browser(service, typed); else Password(service, typed, called);
    }
    /// <summary>An address tells which service it is with, on whatever page it was typed. The page of that service takes over, with what was typed. A company's own domain could be with anyone and changes nothing.</summary>
    bool Moved(KnownService? here, string address, string called = "")
    {
        if (again != null || KnownServices.For(address) is not { } found || found == here) return false;
        if (found.Closed is { } why) { Wrong(why); return true; }
        Begin(found, address.Trim(), called);
        var told = Wrapped($"This address is with {found.Name}.", "Ink", Type.Body).Id("SignIn.Moved"); AutomationProperties.SetLiveSetting(told, AutomationLiveSetting.Polite); told.Margin = new(0, Space.X2, 0, 0); page.Children.Insert(page.Children.IndexOf(head) + 1, told); return true;
    }
    /// <summary>The same as soon as the person goes on to the next field.</summary>
    void Follow(KnownService? here, TextBox address, TextBox? name) => address.LostFocus += (_, _) => Dispatcher.InvokeAsync(() =>
    {
        if (address.IsVisible && FocusManager.GetFocusedElement(window) is TextBox or PasswordBox) Moved(here, address.Text, name?.Text ?? "");
    }, DispatcherPriority.Input);

    void Browser(KnownService service, string typed = "")
    {
        bool google = service.Kind == MailService.Google, personal = service == KnownServices.OutlookCom, known = desk.Registrations.For(service.Kind, personal) != null;
        if (!known && !google) { Register(service, typed); return; }
        string name = google ? "Google" : "Microsoft";
        Start(name.ToLowerInvariant(), again == null ? $"Sign in to {service.Name}" : $"Sign in to {again.Address} again", known
            ? $"Your browser opens {name}’s own page. Correspo never sees your password there, and the page tells you what Correspo may do in your mailbox."
            : "You sign in on Google’s own page, with a passkey or your phone as usual. Google doesn’t know this copy of Correspo yet, so you set that up once. It is free and takes about five minutes.",
            again == null ? Choose : google && !again.Browser ? () => Password(service) : null);
        if (!known)
        {
            Finish("Set up Sign in with Google", () => Register(service)); Aside("Use an app password instead", () => Password(service)).Id("SignIn.AppPassword"); Focus(go!); return;
        }
        if (google && again is { Browser: true } && desk.Registrations.Own(service.Kind))
        {
            Put(Wrapped("Does Google ask for this every week? Then your registration is still set to “Testing”. Choose “Publish app” there first, and the next sign-in lasts.", "Sub", Type.Secondary), Space.X2);
            Aside("Open the registration’s audience page", () => Links.Browse(window, new("https://console.cloud.google.com/auth/audience")));
        }
        var address = Field("Email address", again?.Address ?? typed, "SignIn.Address", "Not required. It fills in the address on the page for you.");
        address.IsReadOnly = again != null; Follow(service, address, null);
        Finish(google ? "Sign in with Google" : "Continue in the browser", () => { if (!Moved(service, address.Text)) _ = BrowserAsync(service, address.Text.Trim()); });
        if (google) Aside("Use an app password instead", () => Password(service)).Id("SignIn.AppPassword");
        if (desk.Registrations.Own(service.Kind, personal)) Aside(google ? "Change the Google registration" : personal ? "Change the registration" : "Change the company registration", () => Register(service));
        Focus(address);
    }
    async Task BrowserAsync(KnownService service, string hint)
    {
        Start("waiting", "Finish in your browser", $"The page of {(service.Kind == MailService.Microsoft ? "Microsoft" : "Google")} is open there. Correspo goes on by itself when you are done.", () => { work?.Cancel(); Browser(service, hint); });
        var bar = new ProgressBar { IsIndeterminate = window.Motion, Height = 3, Margin = new(0, Space.X6, 0, 0) }.Named("Waiting for the browser"); page.Children.Add(bar);
        var repeat = Aside("Open the page again", setup.ShowAgain);
        await RunAsync(cancel => setup.BrowserAsync(service.Kind, hint.Length > 0 ? hint : null, again, () => { repeat.Show(false); Say("Checking the mailbox…"); }, cancel, service), () => Browser(service, hint));
    }

    /// <summary>What Microsoft or Google has to know about Correspo. A published version brings this along, and then nobody sees this page.</summary>
    void Register(KnownService service, string typed = "")
    {
        bool microsoft = service.Kind == MailService.Microsoft, personal = service == KnownServices.OutlookCom; var now = desk.Registrations.For(service.Kind, personal);
        Start("register", personal ? "One more step for Outlook.com" : microsoft ? "Introduce Correspo to your company" : "Set up Sign in with Google",
            personal ? "Microsoft only lets registered programs into Outlook.com and Hotmail, and no longer takes a password from them. Somebody makes the registration once, and it works for every private address."
            : microsoft ? "Microsoft 365 only lets in programs that somebody in the company has registered. An administrator does this once, in about five minutes, and everybody there can sign in afterwards."
            : "Google only lets in programs that it knows. You do this once, on this PC.", again != null && microsoft ? null : microsoft ? Choose : () => Browser(service));
        if (microsoft)
        {
            Numbered(1, "In Microsoft Entra, open App registrations and choose New registration." + (personal ? " This takes a work, school or Azure account. A private one alone isn’t enough." : ""), ("Open Microsoft Entra", "https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade"));
            Numbered(2, $"Name it Correspo and {(personal ? "choose “Personal accounts only”" : "keep “Accounts in this organizational directory only”")}. Under Redirect URI choose “Public client/native (mobile & desktop)” and enter this address:", copy: "http://localhost");
            Numbered(3, personal ? "Choose Register. Copy the application ID from the next page and paste it here. If somebody has made a registration already, their ID works too." : "Choose Register. The next page shows two IDs. Copy both of them here.");
        }
        else
        {
            Numbered(1, "Open Google’s page for programs you use yourself. Sign in there with the Gmail account you want to read here.", ("Open Google’s page", "https://console.cloud.google.com/auth/overview/personal"));
            Numbered(2, "Choose “Desktop app” as the application type, accept the terms and choose Continue.");
            Numbered(3, "Google now shows a client ID and a client secret. It shows the secret only this once, so copy both of them here before you close that window.");
            Numbered(4, "Switch on the Gmail API for the same project: choose Enable on this page.", ("Open the Gmail API", "https://console.cloud.google.com/apis/library/gmail.googleapis.com"));
            Put(Wrapped("Made this way, it works for this one Google account. For several accounts, make an ordinary registration of the type “Desktop app” instead.", "Sub", Type.Secondary), Space.X3);
            Aside("Open Google’s ordinary registrations", () => Links.Browse(window, new("https://console.cloud.google.com/auth/clients")));
        }
        var client = Field(microsoft ? "Application (client) ID" : "Client ID", now?.Client ?? "", "SignIn.Client"); var second = personal ? null : Field(microsoft ? "Directory (tenant) ID" : "Client secret", (microsoft ? now?.Tenant : now?.Secret) ?? "", "SignIn.Second");
        Finish("Save and continue", () =>
        {
            string more = second?.Text.Trim() ?? Registration.Private; var made = microsoft ? new Registration(client.Text.Trim(), null, more) : new Registration(client.Text.Trim(), more);
            if (microsoft && more.Length == 0) { Wrong("The directory ID is needed too. It is on the same page, just below the application ID."); second!.Focus(); return; }
            if (Registrations.Problem(service.Kind, made) is { } why) { Wrong(why); (second == null || Registrations.Problem(service.Kind, made with { Tenant = "common", Secret = "-" }) != null ? client : second).Focus(); return; }
            try { desk.Registrations.Save(service.Kind, made, personal); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MailException) { Wrong(Desk.Explain(ex)); return; }
            Browser(service, typed);
        });
        Focus(client);
    }

    void Password(KnownService? service, string typed = "", string called = "")
    {
        bool google = service?.Kind == MailService.Google, paged = google && AccountSetup.GooglePage; var kind = service?.Kind ?? MailService.Other; string label = service?.Secret ?? "Password";
        Start("password", again != null ? $"Sign in to {again.Address} again" : paged ? "Use an app password for Gmail" : service != null ? $"Sign in to {service.Name}" : "Sign in with a password",
            google && !paged && again is { Browser: true } ? "Correspo now signs in to Gmail with an app password. Your mail, drafts and settings stay as they are." : service?.Lead ?? "Correspo uses this password for your mail server only. Windows encrypts it on this PC.",
            again == null ? paged ? () => Browser(service!) : Choose : paged && again.Browser ? () => Browser(service!) : null);
        for (int i = 0; i < service?.Steps.Count; i++) Numbered(i + 1, service.Steps[i].Text, service.Steps[i] is { Label: { } text, Link: { } link } ? (text, link) : null);
        if (service == null && again == null) Put(Wrapped("Is it a company’s address? Many are with Microsoft 365 or Gmail. Then go back and choose that one.", "Sub", Type.Secondary), 0);
        if (service?.Note is { } note) Put(Wrapped(note, "Sub", Type.Secondary), Space.X4);
        if (service?.More is { Label: { } about, Link: { } there }) Aside(about, () => Links.Browse(window, new(there)));
        var address = Field("Email address", again?.Address ?? typed, "SignIn.Address"); address.IsReadOnly = again != null;
        TextBox? name = again == null ? Field("Your name", called, "SignIn.Name", "People see this next to your address.") : null; Follow(service, address, name);
        ComboBox? place = null;
        if (again == null && service?.Places.Count > 0)
        {
            place = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch }.Named($"Where your {service.Name} account is").Id("SignIn.Place"); foreach (var (where, _) in service.Places) place.Items.Add(where); place.SelectedIndex = 0;
            Labelled($"Where your {service.Name} account is", place, "The web address shows it when your mail is open there.");
        }
        var secret = new PasswordBox { PasswordChar = '●' }.Named(label).Id("SignIn.Password"); Labelled(label, secret, null);

        // The servers follow the address until the person changes them. They show only when they are needed.
        (ServerAddress Incoming, ServerAddress Outgoing) Usual(string at) => again is { Incoming: { } i, Outgoing: { } o } ? (i, o) : service?.Incoming != null ? service.Servers(at, place == null ? null : service.Places[place.SelectedIndex].End) : MailServices.Servers(at, kind);
        TextBox? user = null, inHost = null, inPort = null, outHost = null, outPort = null; ComboBox? inSafe = null, outSafe = null; bool own = false, filling = false; StackPanel? servers = null;
        if (!google)
        {
            servers = new StackPanel(); servers.Show(service == null && again?.Incoming != null);
            Aside("Server settings", () => servers.Show(!servers.IsVisible)).Id("SignIn.Servers"); page.Children.Add(servers);
            user = Field("User name", again?.User ?? "", "SignIn.User", service?.ByName == true ? "Usually the part of your address before the @. If that is refused, enter the whole address." : "Usually your address.", servers);
            (inHost, inPort, inSafe) = Server("Incoming mail (IMAP)", "SignIn.In", servers); (outHost, outPort, outSafe) = Server("Outgoing mail (SMTP)", "SignIn.Out", servers);
            void Fill()
            {
                if (own || service?.Incoming == null && again?.Incoming == null && !(address.Text.Split('@') is [{ Length: > 0 }, { Length: > 3 } d] && d.Contains('.'))) return;
                var (i, o) = Usual(address.Text.Trim()); filling = true; inHost.Text = i.Host; inPort.Text = i.Port.ToString(); inSafe.SelectedIndex = i.Security == Security.Tls ? 0 : 1; outHost.Text = o.Host; outPort.Text = o.Port.ToString(); outSafe.SelectedIndex = o.Security == Security.Tls ? 0 : 1; filling = false;
            }
            Fill(); own = again?.Incoming != null; address.TextChanged += (_, _) => Fill(); if (place != null) place.SelectionChanged += (_, _) => Fill();
            foreach (var box in new[] { inHost, inPort, outHost, outPort }) box.TextChanged += (_, _) => { if (!filling) own = true; };
            foreach (var box in new[] { inSafe, outSafe }) box.SelectionChanged += (_, _) => { if (!filling) own = true; };
        }
        Finish("Sign in", () =>
        {
            string at = address.Text.Trim(), word = secret.Password;
            if (at.Split('@') is not [{ Length: > 0 }, { Length: > 2 }] || at.Contains(' ')) { Wrong("Enter your whole email address."); address.Focus(); return; }
            if (Moved(service, at, name?.Text ?? "")) return;
            if (again == null && service?.OwnOnly is { } only && !service.Owns(at)) { Wrong(only); address.Focus(); return; }
            if (service?.Made == true) word = string.Concat(word.Where(c => !char.IsWhiteSpace(c)));
            if (word.Length == 0) { Wrong(service?.Made == true ? $"Paste the {char.ToLowerInvariant(label[0])}{label[1..]}." : "Enter your password."); secret.Focus(); return; }
            var (incoming, outgoing) = Usual(at);
            if (own)
            {
                if (!int.TryParse(inPort!.Text, out int ip) || !int.TryParse(outPort!.Text, out int op) || ip is < 1 or > 65535 || op is < 1 or > 65535 || inHost!.Text.Trim().Length == 0 || outHost!.Text.Trim().Length == 0) { servers!.Show(true); Wrong("Both servers need a name and a port."); return; }
                (incoming, outgoing) = (incoming with { Host = Host(inHost), Port = ip, Security = inSafe!.SelectedIndex == 0 ? Security.Tls : Security.StartTls }, outgoing with { Host = Host(outHost), Port = op, Security = outSafe!.SelectedIndex == 0 ? Security.Tls : Security.StartTls });
            }
            string login = user?.Text.Trim() is { Length: > 0 } u ? u : service?.Login(at) ?? at, shown = name?.Text.Trim() ?? again!.Name;
            page.IsEnabled = false; Say("Signing in…");
            _ = RunAsync(cancel => setup.PasswordAsync(kind, at, shown, login, word, incoming, outgoing, again, cancel, service), () => { page.IsEnabled = true; if (service == null) servers?.Show(true); });
        });
        // Only the number of this PC is certain to be this PC, and only there a certificate of the server's own is accepted.
        static string Host(TextBox box) => box.Text.Trim() is var h && h.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : h;
        if (paged && again is { Browser: false }) Aside("Sign in with Google instead", () => Browser(service!));
        Focus(again != null || typed.Length > 0 && called.Length > 0 ? secret : typed.Length > 0 ? name! : address);
    }

    // ---- Doing it ----------------------------------------------------------------------------------------------------

    /// <param name="failed">Puts the page back so the person can try again. The reason is shown after it.</param>
    async Task RunAsync(Func<CancellationToken, Task<MailAccount>> run, Action failed)
    {
        work?.Cancel(); var mine = work = new CancellationTokenSource();
        try { var account = await run(mine.Token); if (!mine.IsCancellationRequested) { window.Activate(); Chosen?.Invoke(Workspace.KindOf(account.Id)); } }
        catch (OperationCanceledException) { page.IsEnabled = true; }
        catch (Exception ex) { if (mine.IsCancellationRequested) return; if (ex is not MailException) desk.Record(ex); page.IsEnabled = true; failed(); Wrong(Desk.Explain(ex)); window.Activate(); }
    }

    // ---- Building blocks ---------------------------------------------------------------------------------------------

    void Start(string step, string title, string? text, Action? leave)
    {
        Step = step; back = leave; page.Children.Clear(); page.IsEnabled = true; problem.Show(false); scroll.ScrollToTop();
        if (leave != null) { var b = Btn("Back", Line(Symbol(Icons.Back, "Sub", 14), Spaced("Back")), () => Back()).Id("SignIn.Back"); b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new(-Metric.ButtonPad - 1, 0, 0, Space.X3); b.ToolTip = null; page.Children.Add(b); }
        head = Wrapped(title, "Ink", 24); head.FontWeight = FontWeights.SemiBold; head.LineHeight = 32; AutomationProperties.SetHeadingLevel(head, AutomationHeadingLevel.Level1); head.Id("SignIn.Title"); page.Children.Add(head);
        if (text != null) Put(Wrapped(text, "Sub", Type.Body), Space.X2);
        Put(new Border { Height = Space.X3 }, 0);
    }
    static TextBlock Spaced(string text) { var t = LabelText(text); t.Margin = new(Space.X2, 0, 0, 0); return t; }
    void Put(FrameworkElement e, double top, Panel? into = null) { e.Margin = new(e.Margin.Left, top, e.Margin.Right, e.Margin.Bottom); (into ?? page).Children.Add(e); }
    /// <summary>The services stand in one list on one ground, so they read as one question.</summary>
    StackPanel List(string? ground, double top = 0)
    {
        var rows = new StackPanel(); var pane = new Border { Child = rows, CornerRadius = new(Metric.PanelRadius), Padding = new(Space.X1) }; if (ground != null) pane.Tint(ground);
        Put(pane, top); return rows;
    }
    void Pick(KnownService s, Panel into) => Pick(s.Name, s.Hint, Marks.Of(s)!, () => Begin(s), s == KnownServices.Microsoft365 ? "SignIn.Microsoft" : s == KnownServices.Gmail ? "SignIn.Google" : "SignIn.At." + s.Id, into);
    Button Pick(string title, string hint, FrameworkElement mark, Action run, string id, Panel into, TextBlock? sign = null)
    {
        mark.VerticalAlignment = VerticalAlignment.Center; mark.Width = Space.X6; if (mark is TextBlock t) t.TextAlignment = TextAlignment.Center;
        var name = LabelText(title, "Ink", Type.Body); name.Margin = new(Space.X4, 0, Space.X3, 0); var more = LabelText(hint, "Sub", Type.Secondary); more.HorizontalAlignment = HorizontalAlignment.Right; more.Margin = new(0, 0, Space.X3, 0);
        foreach (var e in new[] { name, more, sign ??= Symbol(Icons.ChevronRight, "Sub", 12) }) e.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel(); row.DockIn(mark); row.DockIn(name); row.DockIn(sign, Dock.Right); row.DockIn(more);
        var b = Btn(title, row, run).Id(id); b.ToolTip = null; b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.Padding = new(Space.X3, 0, Space.X3, 0); b.MinHeight = Metric.SubjectRow; AutomationProperties.SetHelpText(b, hint);
        into.Children.Add(b); return b;
    }
    void Numbered(int n, string text, (string Text, string Link)? open = null, string? copy = null)
    {
        var row = new DockPanel(); var number = LabelText(n + ".", "Ink", Type.Body); number.Width = Space.X6; number.VerticalAlignment = VerticalAlignment.Top; row.DockIn(number); var words = new StackPanel(); words.Children.Add(Wrapped(text, "Ink", Type.Body)); row.DockIn(words); Put(row, Space.X3);
        Button Small(string label, Action run) { var b = Btn(label, LabelText(label, "Accent"), run); b.ToolTip = null; b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new(-Metric.ButtonPad - 1, 2, 0, 0); words.Children.Add(b); return b; }
        if (open is { } o) Small(o.Text, () => Links.Browse(window, new Uri(o.Link)));
        if (copy != null) { Button b = null!; b = Small("Copy " + copy, () => { try { Clipboard.SetText(copy); ((TextBlock)b.Content).Text = "Copied"; } catch (System.Runtime.InteropServices.ExternalException) { Wrong("Another program is using the clipboard. Try again."); } }); }
    }
    TextBox Field(string label, string text, string id, string? help = null, Panel? into = null) { var box = new TextBox { Text = text }.Named(label).Id(id); Labelled(label, box, help, into); box.Settled(); return box; }
    void Labelled(string label, Control box, string? help, Panel? into = null)
    {
        Put(LabelText(label, "Ink", Type.Secondary), Space.X4, into); Put(box, Space.X1, into);
        if (help != null) { Put(Wrapped(help, "Sub", Type.Caption), Space.X1, into); AutomationProperties.SetHelpText(box, help); }
    }
    (TextBox Host, TextBox Port, ComboBox Safe) Server(string label, string id, Panel into)
    {
        var row = new Grid(); row.ColumnDefinitions.Add(new()); row.ColumnDefinitions.Add(new() { Width = new(76) }); row.ColumnDefinitions.Add(new() { Width = new(128) });
        var host = new TextBox().Named(label + ", server").Id(id + ".Host"); var port = new TextBox { Margin = new(Space.X2, 0, Space.X2, 0) }.Named(label + ", port").Id(id + ".Port"); var safe = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch }.Named(label + ", encryption").Id(id + ".Security");
        // There is no choice without encryption: the password would cross the network in the open.
        safe.Items.Add("TLS"); safe.Items.Add("STARTTLS"); safe.SelectedIndex = 0; row.Children.Add(host); row.Children.Add(port.At(0, 1)); row.Children.Add(safe.At(0, 2));
        Put(LabelText(label, "Ink", Type.Secondary), Space.X4, into); Put(row, Space.X1, into); return (host, port, safe);
    }
    Button? go;
    void Finish(string text, Action run)
    {
        Put(problem, Space.X4); go = Btn(text, text, run, "Primary").Id("SignIn.Go"); go.ToolTip = null; go.IsDefault = true; go.MinWidth = 140; go.HorizontalAlignment = HorizontalAlignment.Left; Put(go, Space.X4);
    }
    Button Aside(string text, Action run) { var b = Btn(text, LabelText(text, "Accent"), run); b.ToolTip = null; b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new(-Metric.ButtonPad - 1, 0, 0, 0); Put(b, Space.X3); return b; }
    void Say(string text) { if (problem.Parent == null) Put(problem, Space.X4); problem.SetResourceReference(TextBlock.ForegroundProperty, "Sub"); problem.Text = text; problem.Show(true); }
    void Wrong(string text) { if (problem.Parent == null) Put(problem, Space.X4); problem.SetResourceReference(TextBlock.ForegroundProperty, "Problem"); problem.Text = text; problem.Show(true); problem.BringIntoView(); }
    void Focus(Control box) => Dispatcher.InvokeAsync(() => { if (IsVisible) box.Focus(); }, DispatcherPriority.Input);
}

/// <summary>The marks by which people know their service. Microsoft's and Google's are drawn as they ask for them beside a sign-in. Every other service has its letter on a colour that suits it.</summary>
static class Marks
{
    static readonly Dictionary<string, (string Letter, string Ground)> letters = new()
    {
        [KnownServices.OutlookCom.Id] = ("O", "#0F6CBD"), ["yahoo"] = ("Y", "#6B21C8"), ["proton"] = ("P", "#6D4AFF"), ["aol"] = ("A", "#3A3F47"), ["fastmail"] = ("F", "#2A5FA8"), ["gmx"] = ("G", "#1C449B"), ["gmx.net"] = ("G", "#1C449B"),
        ["mail.com"] = ("m", "#0A5C8F"), ["mailbox.org"] = ("m", "#3F7D20"), ["posteo"] = ("P", "#5B7F1C"), ["web.de"] = ("W", "#8A6A00"), ["yandex"] = ("Y", "#C93A1E"), ["zoho"] = ("Z", "#B3282D")
    };
    /// <returns>Null for a service without a mark of its own.</returns>
    public static FrameworkElement? Of(KnownService? s) => s?.Id == "icloud" ? Cloud() : s?.Kind == MailService.Google ? Google() : s == KnownServices.Microsoft365 ? Microsoft() : s != null && letters.TryGetValue(s.Id, out var l) ? Letter(l.Letter, l.Ground) : null;
    static Grid Letter(string letter, string ground)
    {
        var sign = LabelText(letter, "Ink", Type.Secondary, true); sign.Foreground = Brushes.White; sign.HorizontalAlignment = HorizontalAlignment.Center; sign.VerticalAlignment = VerticalAlignment.Center;
        // The row decides how much room the mark gets, and the square stays one.
        var mark = new Grid(); mark.Children.Add(new Border { Width = 20, Height = 20, CornerRadius = new(5), Background = ColorOf(ground), Child = sign }); return mark;
    }
    static FrameworkElement Cloud() => Drawn(20, ("#2F86E8", "M5,16.8 A4.5,4.5 0 0 1 4.3,7.9 A5.9,5.9 0 0 1 15.5,7 A4.9,4.9 0 0 1 15.1,16.8 Z"));
    static Viewbox Drawn(double side, params (string Colour, string Path)[] parts)
    {
        var all = new DrawingGroup(); all.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new(0, 0, side, side)))); foreach (var (colour, path) in parts) all.Children.Add(new GeometryDrawing(ColorOf(colour), null, Geometry.Parse(path)));
        all.Freeze(); return new() { Width = 20, Height = 20, Child = new Image { Source = new DrawingImage(all) } };
    }
    public static FrameworkElement Microsoft() => Drawn(21, ("#F25022", "M0,0H10V10H0Z"), ("#7FBA00", "M11,0H21V10H11Z"), ("#00A4EF", "M0,11H10V21H0Z"), ("#FFB900", "M11,11H21V21H11Z"));
    public static FrameworkElement Google() => Drawn(48, ("#EA4335", "M24 9.5c3.54 0 6.71 1.22 9.21 3.6l6.85-6.85C35.9 2.38 30.47 0 24 0 14.62 0 6.51 5.38 2.56 13.22l7.98 6.19C12.43 13.72 17.74 9.5 24 9.5z"),
        ("#4285F4", "M46.98 24.55c0-1.57-.15-3.09-.38-4.55H24v9.02h12.94c-.58 2.96-2.26 5.48-4.78 7.18l7.73 6c4.51-4.18 7.09-10.36 7.09-17.65z"),
        ("#FBBC05", "M10.53 28.59c-.48-1.45-.76-2.99-.76-4.59s.27-3.14.76-4.59l-7.98-6.19C.92 16.46 0 20.12 0 24c0 3.88.92 7.54 2.56 10.78l7.97-6.19z"),
        ("#34A853", "M24 48c6.48 0 11.93-2.13 15.89-5.81l-7.73-6c-2.15 1.45-4.92 2.3-8.16 2.3-6.26 0-11.57-4.22-13.47-9.91l-7.98 6.19C6.51 42.62 14.62 48 24 48z"));
}

/// <summary>The sign-in page in a window of its own, for adding an account later or signing in again.</summary>
sealed class SignInWindow : FrameWindow
{
    internal SignInView View { get; }
    public SignInWindow(FrameWindow owner, MailAccount? again = null) : base(owner.Desk, again == null ? "Add account" : "Sign in again", 536, 720, 460, 420)
    {
        Owner = owner; ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner; Caption(Title, Icons.AddPerson); Band.Tint("Paper"); Root.Tint("Paper"); this.Tint("Paper");
        View = new(this, again) { Margin = new(Space.X8 + Space.X4, Space.X4, 0, Space.X6) }; Root.DockIn(View);
        View.Chosen += kind => { Close(); if (Home(owner) is { } main) _ = main.SwitchAsync(kind); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) { e.Handled = true; if (!View.Back()) Close(); } };
    }
    static MainWindow? Home(FrameWindow owner) => owner as MainWindow ?? Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(m => m.Desk == owner.Desk);
    public static void Open(FrameWindow owner, MailAccount? again = null)
    {
        if (Application.Current.Windows.OfType<SignInWindow>().FirstOrDefault(w => w.Desk == owner.Desk) is { } open) { open.Activate(); return; }
        new SignInWindow(owner, again).Show();
    }
}
