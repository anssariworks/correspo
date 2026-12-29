namespace Correspo.SignIn;

/// <summary>One thing to do at the service before a mail program may in, with the page where it is done.</summary>
public sealed record ServiceStep(string Text, string? Label = null, string? Link = null);

/// <summary>
/// A mail service that people know by name: its addresses, its servers, what it wants done before another program may in, and what its refusals mean.
/// Where every fact comes from is written down in docs/ACCOUNTS.md.
/// </summary>
public sealed record KnownService(string Id, string Name, MailService Kind = MailService.Other)
{
    /// <summary>A few words beside the name in the list.</summary>
    public string Hint { get; init; } = "";
    /// <summary>The domains that belong to this service alone. "*.example" stands for everything below it.</summary>
    public IReadOnlyList<string> Domains { get; init; } = [];
    public ServerAddress? Incoming { get; init; }
    public ServerAddress? Outgoing { get; init; }
    /// <summary>It puts a copy of what was sent into Sent by itself.</summary>
    public bool FilesSent { get; init; }
    /// <summary>The servers know people by what stands before the @. iCloud's outgoing one wants the whole address all the same.</summary>
    public bool ByName { get; init; }
    public bool SendsByAddress { get; init; }
    /// <summary>What goes into the password field, by the service's own name for it.</summary>
    public string Secret { get; init; } = "App password";
    /// <summary>The service makes this password itself and shows it in groups. The gaps are only for the eye.</summary>
    public bool Made { get; init; } = true;
    public string Lead { get; init; } = "";
    public IReadOnlyList<ServiceStep> Steps { get; init; } = [];
    public string? Note { get; init; }
    public ServiceStep? More { get; init; }
    /// <summary>Where the service keeps its accounts apart by country, each place with the end of its servers' names.</summary>
    public IReadOnlyList<(string Name, string End)> Places { get; init; } = [];
    /// <summary>What to say to an address of another domain, where the service takes only its own.</summary>
    public string? OwnOnly { get; init; }
    /// <summary>What its servers are called in a sentence.</summary>
    public string? Speaker { get; init; }
    /// <summary>The way out of a refused password, of a normal password where an app password is wanted, of IMAP being off, and of a program on this PC that isn't running.</summary>
    public string? Wrong { get; init; }
    public string? NeedsApp { get; init; }
    public string? Off { get; init; }
    public string? Away { get; init; }
    /// <summary>Why no other program can open its mailboxes.</summary>
    public string? Closed { get; init; }

    public bool Owns(string address) => KnownServices.DomainOf(address) is { Length: > 0 } at && Domains.Any(d => d.StartsWith("*.", StringComparison.Ordinal) ? at.EndsWith(d[1..], StringComparison.Ordinal) : at == d);
    /// <summary>The name to sign in with.</summary>
    public string Login(string address) => ByName && Owns(address) ? address[..address.LastIndexOf('@')] : address;
    /// <param name="place">One of <see cref="Places"/>, or null for the first.</param>
    public (ServerAddress Incoming, ServerAddress Outgoing) Servers(string address, string? place = null)
    {
        var (i, o) = (Incoming!, Outgoing!);
        if (Places.Count > 0)
        {
            // Zoho has servers of their own for companies in some places. In the others everybody shares one.
            string end = place ?? Places[0].End, own = end is "zoho.com" or "zoho.eu" or "zoho.in" && !Owns(address) ? "pro" : "";
            (i, o) = (i with { Host = $"imap{own}.{end}" }, o with { Host = $"smtp{own}.{end}" });
        }
        return (i, SendsByAddress ? o with { User = address } : o);
    }
}

/// <summary>The services Correspo knows. Everything about one of them is here, so a service is added or corrected in one place.</summary>
public static class KnownServices
{
    static ServerAddress Tls(string host, int port) => new(host, port, Security.Tls);
    static ServerAddress Upgraded(string host, int port) => new(host, port, Security.StartTls);
    static string[] Ends(string name, string ends) => [.. ends.Split(' ').Select(e => name + "." + e)];

    public static KnownService Microsoft365 { get; } = new("microsoft365", "Microsoft 365", MailService.Microsoft) { Hint = "Work or school", Domains = ["*.onmicrosoft.com"] };
    public static KnownService OutlookCom { get; } = new("outlook.com", "Outlook.com", MailService.Microsoft)
    {
        Hint = "Also Hotmail and Live",
        Domains = [.. Ends("outlook", "com at be cl cz de dk es fr hu ie in it jp kr lv my ph pt sa sg sk co.id co.il co.th com.ar com.au com.br com.gr com.tr com.vn"),
            .. Ends("hotmail", "com be ca cl cz de dk es fi fr gr hu it lt lv my nl no ph rs se sg sk co.id co.il co.in co.jp co.kr co.th co.uk co.za com.ar com.au com.br com.hk com.tr com.tw com.vn"),
            .. Ends("live", "com at be ca cl cn de dk fi fr hk ie in it jp nl no ru se co.jp co.kr co.uk co.za com.ar com.au com.mx com.my com.ph com.pt com.sg"), "msn.com", "windowslive.com", "livemail.tw"]
    };
    public static KnownService Gmail { get; } = new("gmail", "Gmail", MailService.Google)
    {
        Domains = ["gmail.com", "googlemail.com"], Incoming = Tls("imap.gmail.com", 993), Outgoing = Tls("smtp.gmail.com", 465),
        Lead = "An app password is made by Google for one program, so your real one stays with you. It ends when you change your Google password or withdraw it.",
        Steps = [new("Turn on 2-Step Verification. A passkey alone isn’t enough. If it is on already, go to the next step.", "Open 2-Step Verification", "https://myaccount.google.com/signinoptions/two-step-verification"),
            new("Make an app password and name it Correspo.", "Open Google’s app passwords", "https://myaccount.google.com/apppasswords"), new("Copy the 16 letters Google shows and paste them here.")],
        Note = "If Google says that app passwords aren’t available, 2-Step Verification is off or knows only security keys, the account belongs to a company or school, or Advanced Protection is on.",
        More = new("", "Read Google’s explanation", "https://support.google.com/accounts/answer/185833"),
        Wrong = "Gmail didn’t accept the address or the app password. Your normal password doesn’t work here, and changing it ends the app passwords you had. Make a new one, then sign in again.",
        NeedsApp = "Gmail wants an app password instead of the normal one. Turn on 2-Step Verification in your Google account and make one there."
    };
    static readonly KnownService yahoo = new("yahoo", "Yahoo")
    {
        FilesSent = true,
        Domains = [.. Ends("yahoo", "com ae at be ca cl cz de dk ee es fi fr gr hr hu ie in it lt lv nl no ph pl pt ro se sg sk co.id co.il co.in co.kr co.nz co.th co.uk co.za com.ar com.au com.br com.co com.hk com.mx com.my com.pe com.ph com.sg com.tr com.tw com.ua com.ve com.vn"), "ymail.com", "rocketmail.com", "myyahoo.com"],
        Incoming = Tls("imap.mail.yahoo.com", 993), Outgoing = Tls("smtp.mail.yahoo.com", 465),
        Lead = "Yahoo lets a mail program in with an app password only. Yahoo makes it for one program, so your real one stays with you.",
        Steps = [new("Open the security page of your Yahoo account.", "Open Yahoo’s security page", "https://login.yahoo.com/account/security"), new("Under External connections, choose Create app password and name it Correspo."), new("Copy the password Yahoo shows and paste it here.")],
        Note = "If Yahoo doesn’t offer one, try in a browser you have used with Yahoo for some days, and not in a private window.",
        Wrong = "Yahoo didn’t accept the address or the app password. Your normal Yahoo password doesn’t work here. Make an app password on Yahoo’s security page, then sign in again."
    };
    static readonly KnownService icloud = new("icloud", "iCloud")
    {
        Domains = ["icloud.com", "me.com", "mac.com"], Incoming = Tls("imap.mail.me.com", 993), Outgoing = Upgraded("smtp.mail.me.com", 587), ByName = true, SendsByAddress = true, Secret = "App-specific password",
        Lead = "Apple lets a mail program in with a password made for it alone, so your real one stays with you.",
        Steps = [new("Open your Apple Account. Two-factor authentication has to be on.", "Open your Apple Account", "https://account.apple.com"), new("Under Sign-In and Security, choose App-Specific Passwords and make one named Correspo."), new("Copy it and paste it here.")],
        Note = "Use your iCloud address here, even if you sign in to Apple with another one.",
        OwnOnly = "Enter your iCloud address. It ends in icloud.com, me.com or mac.com. An address of your own can be added afterwards in Preferences, under Also send from.",
        Wrong = "iCloud didn’t accept the address or the app-specific password. Your Apple password doesn’t work here, and changing it ends the ones you had made. Make a new one, then sign in again."
    };
    /// <summary>Proton's mail is encrypted by Proton, so other programs only reach it through Proton's own program on the same PC.</summary>
    public static KnownService Proton { get; } = new("proton", "Proton Mail")
    {
        Domains = ["proton.me", "protonmail.com", "pm.me", "protonmail.ch"], Incoming = Upgraded("127.0.0.1", 1143), Outgoing = Upgraded("127.0.0.1", 1025), Secret = "Password from Bridge", Speaker = "Proton Mail Bridge",
        Lead = "Proton encrypts your mail itself, so other programs reach it only through Proton’s own app on this PC, Proton Mail Bridge. Bridge needs a paid Proton plan.",
        Steps = [new("Install Proton Mail Bridge and sign in there.", "Open Proton’s page for Bridge", "https://proton.me/mail/bridge"), new("In Bridge, choose your account and open Mailbox details."), new("Copy the password shown there and paste it here. It isn’t your Proton password.")],
        Note = "Bridge has to be running whenever Correspo fetches or sends mail. It proves itself with a certificate of its own. Correspo remembers that one the first time and accepts no other.",
        Wrong = "Proton Mail Bridge didn’t let Correspo in. Check that Bridge is signed in, then copy the password again from Mailbox details. Your Proton password doesn’t work here.",
        Away = "Proton Mail Bridge isn’t answering on this PC. Open Bridge, then try again. If it uses other ports, enter them under Server settings."
    };
    static readonly KnownService aol = new("aol", "AOL")
    {
        FilesSent = true,
        Domains = [.. Ends("aol", "com de it fr es se co.uk co.nz com.au com.ar com.br com.mx"), "aim.com", "netscape.net", "compuserve.com", "cs.com", "wmconnect.com"],
        Incoming = Tls("imap.aol.com", 993), Outgoing = Tls("smtp.aol.com", 465),
        Lead = "AOL lets a mail program in with an app password only. AOL makes it for one program, so your real one stays with you.",
        Steps = [new("Open the security page of your AOL account.", "Open AOL’s security page", "https://login.aol.com/account/security"), new("Choose Generate app password and name it Correspo."), new("Copy the password AOL shows and paste it here.")],
        Note = "AOL doesn’t offer app passwords to every account, and its support can’t change that.",
        Wrong = "AOL didn’t accept the address or the app password. Your normal AOL password doesn’t work here. Make an app password on AOL’s security page, then sign in again."
    };
    static readonly KnownService fastmail = new("fastmail", "Fastmail")
    {
        Domains = ["fastmail.com", "fastmail.fm"], Incoming = Tls("imap.fastmail.com", 993), Outgoing = Tls("smtp.fastmail.com", 465),
        Lead = "Fastmail lets a mail program in with an app password only, so your real one stays with you.",
        Steps = [new("Open Fastmail’s settings for privacy and security.", "Open Fastmail’s settings", "https://app.fastmail.com/settings/security"), new("Choose Manage app passwords and make one for Correspo."), new("Copy it and paste it here.")],
        Note = "Fastmail’s Basic plan doesn’t let other mail programs in.",
        Wrong = "Fastmail didn’t accept the address or the app password. Your normal Fastmail password doesn’t work here. Make an app password in its settings, then sign in again."
    };
    static readonly KnownService gmx = new("gmx", "GMX")
    {
        Domains = Ends("gmx", "com tm us co.uk es fr ca cn co.in com.br com.my hk ie ph pt ru se sg tw com.tr it li"), Incoming = Tls("imap.gmx.com", 993), Outgoing = Upgraded("mail.gmx.com", 587), Made = false,
        Lead = "GMX lets a mail program in once you have switched that on.",
        Steps = [new("In GMX, open Email, then Settings, and allow access under POP3 & IMAP.", "Read how in GMX’s help", "https://support.gmx.com/pop-imap/toggle.html"), new("Under Security Options, make an application-specific password named Correspo. If GMX offers you none, your normal password works."), new("Paste it here.")],
        Note = "GMX switches this access off again when nobody uses it for a long time.",
        Wrong = "GMX didn’t let Correspo in. Either the address or the password is wrong, or access for mail programs is switched off in GMX’s settings, under POP3 & IMAP."
    };
    static readonly KnownService gmxNet = gmx with
    {
        Id = "gmx.net", Domains = Ends("gmx", "net de at ch eu biz org info"), Incoming = Tls("imap.gmx.net", 993), Outgoing = Upgraded("mail.gmx.net", 587),
        Steps = [new("In GMX, open E-Mail-Einstellungen, then POP3/IMAP, and allow access.", "Read how in GMX’s help", "https://hilfe.gmx.net/pop-imap/einschalten.html"), new("Under Account verwalten, Login & Sicherheit, make an App-Passwort named Correspo. If GMX offers you none, your normal password works."), new("Paste it here.")],
        Wrong = "GMX didn’t let Correspo in. Either the address or the password is wrong, or access for mail programs is switched off in E-Mail-Einstellungen, under POP3/IMAP."
    };
    static readonly KnownService mailCom = new("mail.com", "mail.com")
    {
        Domains = ["mail.com", "email.com", "post.com", "usa.com", "accountant.com", "consultant.com", "dr.com", "engineer.com", "cheerful.com", "techie.com", "linuxmail.org", "europe.com", "london.com", "uymail.com", "myself.com", "iname.com", "writeme.com"],
        Incoming = Tls("imap.mail.com", 993), Outgoing = Upgraded("smtp.mail.com", 587), Secret = "Password", Made = false,
        Lead = "mail.com lets other mail programs in with its Premium plan only, once you have switched that on.",
        Steps = [new("In mail.com, open Email, then Settings, and allow access under POP3 & IMAP.", "Read how in mail.com’s help", "https://support.mail.com/pop-imap/toggle.html"), new("Enter your address and your mail.com password here.")],
        Note = "mail.com switches this access off again when nobody uses it for a long time.",
        Wrong = "mail.com didn’t let Correspo in. Either the address or the password is wrong, the plan isn’t Premium, or access is switched off in mail.com’s settings, under POP3 & IMAP."
    };
    static readonly KnownService mailboxOrg = new("mailbox.org", "mailbox.org")
    {
        Domains = ["mailbox.org"], Incoming = Tls("imap.mailbox.org", 993), Outgoing = Tls("smtp.mailbox.org", 465), Secret = "Password", Made = false,
        Lead = "Your normal password works, unless you sign in to mailbox.org with a second step as well.",
        Steps = [new("With a second step, make a password for mail programs. It is in All settings, under Security, Email app-passwords.", "Read how in mailbox.org’s help", "https://kb.mailbox.org/en/private/security-privacy-article/email-app-passwords"), new("Enter your address and the password here.")],
        Wrong = "mailbox.org didn’t accept the address or the password. If you sign in there with a second step, make a password for mail programs in its settings, under Security."
    };
    static readonly KnownService posteo = new("posteo", "Posteo")
    {
        Domains = Ends("posteo", "de at be ca ch cl co co.uk com com.br cr cz dk ee es eu fi gl gr hn hr hu ie in is it jp la li lt lu me mx my net nl no nz org pe pl pm pt ro se sg si tn uk us"),
        Incoming = Tls("posteo.de", 993), Outgoing = Tls("posteo.de", 465), Secret = "Password", Made = false, Lead = "Posteo takes your address and your Posteo password. Windows encrypts it on this PC."
    };
    static readonly KnownService webDe = new("web.de", "WEB.DE")
    {
        Domains = ["web.de"], Incoming = Tls("imap.web.de", 993), Outgoing = Upgraded("smtp.web.de", 587), ByName = true, Made = false,
        Lead = "WEB.DE lets a mail program in once you have switched that on.",
        Steps = [new("In WEB.DE, open E-Mail-Einstellungen, then POP3/IMAP, and allow access.", "Read how in WEB.DE’s help", "https://hilfe.web.de/pop-imap/einschalten.html"), new("Under Account verwalten, Login & Sicherheit, make an App-Passwort named Correspo. If WEB.DE offers you none, your normal password works."), new("Paste it here.")],
        Note = "WEB.DE switches this access off again when nobody uses it for a long time.",
        Wrong = "WEB.DE didn’t let Correspo in. Either the address or the password is wrong, or access for mail programs is switched off in E-Mail-Einstellungen, under POP3/IMAP."
    };
    static readonly KnownService yandex = new("yandex", "Yandex")
    {
        Domains = [.. Ends("yandex", "com ru net by kz ua"), "ya.ru", "narod.ru"], Incoming = Tls("imap.yandex.com", 993), Outgoing = Tls("smtp.yandex.com", 465), ByName = true,
        Lead = "Yandex lets a mail program in with an app password, once you have switched that on.",
        Steps = [new("In the settings of Yandex Mail, open Email clients and allow imap.yandex.com and app passwords.", "Open the settings of Yandex Mail", "https://mail.yandex.com/#setup/client"), new("Make an app password of the type Mail. Yandex shows it only once.", "Open Yandex’s app passwords", "https://id.yandex.com/security/app-passwords"), new("Copy it and paste it here.")],
        Wrong = "Yandex didn’t let Correspo in. Either the address or the app password is wrong, or IMAP is switched off in the settings of Yandex Mail, under Email clients."
    };
    static readonly KnownService zoho = new("zoho", "Zoho")
    {
        FilesSent = true,
        Domains = [.. Ends("zohomail", "com eu in jp com.au"), "zoho.com"], Incoming = Tls("imap.zoho.com", 993), Outgoing = Tls("smtp.zoho.com", 465), Secret = "Password", Made = false,
        Places = [("United States, zoho.com", "zoho.com"), ("Europe, zoho.eu", "zoho.eu"), ("India, zoho.in", "zoho.in"), ("Australia, zoho.com.au", "zoho.com.au"), ("Japan, zoho.jp", "zoho.jp")],
        Lead = "Zoho lets a mail program in once you have switched that on. Newer free plans don’t have the switch.",
        Steps = [new("In Zoho Mail’s settings, open Mail Accounts, choose your address and tick IMAP Access.", "Open Zoho Mail", "https://mail.zoho.com"), new("If you sign in there with a second step, make an app password in your Zoho account, under Security.", "Open your Zoho account", "https://accounts.zoho.com"), new("Enter that app password here. Without a second step, enter your normal one.")],
        Wrong = "Zoho didn’t accept the address or the password. Check both, and in which place your Zoho account is. With a second step, Zoho wants an app password.",
        NeedsApp = "Zoho wants an app password, because you sign in there with a second step. Make one in your Zoho account, under Security.",
        Off = "IMAP is switched off in Zoho Mail. Switch it on in its settings, under Mail Accounts, then try again."
    };
    static readonly KnownService tuta = new("tuta", "Tuta") { Domains = ["tuta.com", "tutanota.com", "tutanota.de", "tutamail.com", "tuta.io", "keemail.me"], Closed = "Tuta doesn’t let other mail programs in, so Correspo can’t open this mailbox. It opens only in Tuta’s own apps." };
    static readonly KnownService hey = new("hey", "HEY") { Domains = ["hey.com"], Closed = "HEY doesn’t let other mail programs in, so Correspo can’t open this mailbox. It opens only in HEY’s own apps." };

    /// <summary>What the sign-in page shows at once, and what it keeps under "More services", in alphabetical order.</summary>
    public static IReadOnlyList<KnownService> First { get; } = [Microsoft365, OutlookCom, Gmail, yahoo, icloud, Proton];
    public static IReadOnlyList<KnownService> Others { get; } = [aol, fastmail, gmx, mailCom, mailboxOrg, posteo, webDe, yandex, zoho];
    public static IReadOnlyList<KnownService> All { get; } = [.. First, .. Others, gmxNet, tuta, hey];

    internal static string DomainOf(string address) => address.Trim().ToLowerInvariant().Split('@') is [{ Length: > 0 }, var at] ? at : "";
    /// <summary>The service an address certainly belongs to. A company's own domain can be with anyone, so it says nothing, and nobody is asked about it.</summary>
    public static KnownService? For(string address) => All.FirstOrDefault(s => s.Owns(address));
    /// <summary>The service of an account. One that was added before services had names is known by its address or its server.</summary>
    public static KnownService? Of(MailAccount account) => All.FirstOrDefault(s => s.Id == account.Brand) ?? account.Service switch
    {
        MailService.Google => Gmail, MailService.Microsoft => OutlookCom.Owns(account.Address) ? OutlookCom : Microsoft365,
        _ => For(account.Address) is { Kind: MailService.Other, Closed: null } s ? s : All.FirstOrDefault(s => s.Kind == MailService.Other && s.Incoming != null && s != Proton && s.Incoming.Host == account.Incoming?.Host)
    };
}
