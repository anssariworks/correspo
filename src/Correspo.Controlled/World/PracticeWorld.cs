namespace Correspo.Controlled;

/// <summary>
/// The fictional world Correspo is practised in: Sam Haddad, who runs annual reports at Northline Reporting and freelances in the evenings,
/// with the clients, colleagues and four months of correspondence that come with that. Every message is sent through the service itself,
/// so each recipient holds the copy they would really have received.
/// </summary>
public static class PracticeWorld
{
    const string Zone = "Asia/Dubai", London = "Europe/London";
    internal const string Sam = "sam.haddad@northline.example", Reports = "reports@northline.example", Freelance = "sam@haddad.example", Personal = "sam@letterbox.example";
    /// <summary>Sam's third account, with mail from family, a cycling club and the dentist. It came in 0.7.0, and an older world gets it when it is opened.</summary>
    internal static bool WithPersonal { get; set; } = true;

    static readonly Dictionary<string, Person> Cast = new()
    {
        ["sam"] = Someone("Sam Haddad", Sam, "Reporting Manager", "Northline Reporting", "0142"),
        ["reports"] = Someone("Northline Reports", Reports, "Shared mailbox", "Northline Reporting", "0140"),
        ["sam2"] = Someone("Sam Haddad", Freelance, "Freelance editor", null, "0177"),
        ["omar"] = Someone("Omar Nasser", "omar.nasser@northline.example", "Managing Director", "Northline Reporting", "0141"),
        ["priya"] = Someone("Priya Raman", "priya.raman@northline.example", "Senior Editor", "Northline Reporting", "0143"),
        ["tom"] = Someone("Tom Ellery", "tom.ellery@northline.example", "Project Coordinator", "Northline Reporting", "0144"),
        ["nadia"] = Someone("Nadia Khoury", "nadia.khoury@northline.example", "Head of Design", "Northline Reporting", "0145"),
        ["helpdesk"] = Someone("IT Service Desk", "helpdesk@northline.example", "Service desk", "Northline Reporting", "0149"),
        ["leen"] = Someone("Leen Qasim", "leen@qasim-translation.example", "Arabic translator", "Qasim Translation", "0201"),
        ["jonas"] = Someone("Jonas Weber", "jonas@weberstudio.example", "Designer", "Weber Studio", "0202"),
        ["dana"] = Someone("Dana Whitfield", "dana.whitfield@cove.example", "Head of Corporate Reporting", "Cove Energy", "0311"),
        ["marcus"] = Someone("Marcus Oyelaran", "marcus.oyelaran@cove.example", "Investor Relations Manager", "Cove Energy", "0312"),
        ["helen"] = Someone("Helen Strand", "helen.strand@cove.example", "General Counsel", "Cove Energy", "0313"),
        ["oldmarcus"] = Someone("Marcus Oyelaran", "m.oyelaran@cove.example", null, null, "0312"),
        ["faisal"] = Someone("Faisal Al Mansour", "faisal.almansour@meridian.example", "Head of Investor Relations", "Meridian Bank", "0411"),
        ["rania"] = Someone("Rania Saleh", "rania.saleh@meridian.example", "Communications Manager", "Meridian Bank", "0412"),
        ["yusuf"] = Someone("Yusuf Darwish", "yusuf.darwish@meridian.example", "Financial Controller", "Meridian Bank", "0413"),
        ["elif"] = Someone("Elif Demir", "elif.demir@harbour.example", "Communications Director", "Harbour Logistics", "0511"),
        ["ben"] = Someone("Ben Carver", "ben.carver@harbour.example", "Company Secretariat", "Harbour Logistics", "0512"),
        ["ingrid"] = Someone("Ingrid Moe", "ingrid.moe@solaria.example", "Sustainability Lead", "Solaria Foods", "0611"),
        ["mats"] = Someone("Mats Lindgren", "mats.lindgren@solaria.example", "Brand Manager", "Solaria Foods", "0612"),
        ["gareth"] = Someone("Gareth Pugh", "gareth.pugh@tarnwater.example", "Regulation Manager", "Tarn Water", "0711"),
        ["sunita"] = Someone("Sunita Rao", "sunita.rao@tarnwater.example", "Reporting Analyst", "Tarn Water", "0712"),
        ["rolf"] = Someone("Rolf Halden", "rolf@haldenprint.example", "Print Manager", "Halden Print", "0801"),
        ["nina"] = Someone("Nina Abara", "nina@quayside.example", "Director", "Quayside Arts", "0802"),
        ["bea"] = Someone("Bea Lindqvist", "bea@oakquill.example", "Publisher", "Oak & Quill", "0803"),
        ["otis"] = Someone("Otis Grant", "otis@oakquill.example", "Accounts", "Oak & Quill", "0804"),
        ["skylark"] = Someone("Skylark Bookings", "bookings@skylark.example", null, null, "0901"),
        ["digest"] = Someone("ReportCraft Weekly", "digest@reportcraft.example", null, null, "0902"),
        ["typenotes"] = Someone("Type Notes", "hello@typenotes.example", null, null, "0903"),
        ["lucky"] = Someone("Prize Office", "office@lucky-draw.invalid", null, null, "0904"),
        ["cheapink"] = Someone("Cheap Ink", "deals@cheapink.invalid", null, null, "0905"),
        ["samp"] = Someone("Sam Haddad", Personal, null, null, "0178"),
        ["maya"] = Someone("Maya Haddad", "maya@letterbox.example", null, null, "0179"),
        ["bilal"] = Someone("Bilal Aziz", "bilal@tuesday-riders.example", "Rides every Tuesday", "Tuesday Riders", "0181"),
        ["dentist"] = Someone("Ivy Lane Dental", "hello@ivylane.example", null, null, "0182"),
        ["library"] = Someone("Harbour Road Library", "desk@harbourroad-library.example", null, null, "0183"),
        ["parcel"] = Someone("Swift Parcel", "news@swiftparcel.example", null, null, "0184"),
        ["landlord"] = Someone("Mill House Residents", "office@millhouse.example", null, null, "0185")
    };
    static readonly string[] AtHome = ["samp", "maya", "bilal", "dentist", "library", "parcel", "landlord"];
    static readonly MailAddress Team = new("Northline Team", "team@northline.example"), Clients = new("AR26 Client Leads", "ar26-leads@northline.example");

    // The telephone numbers come from the range the UK keeps free for drama.
    static Person Someone(string name, string address, string? title, string? company, string extension) => new(new(name, address), title, company, Phone: "+44 20 7946 " + extension);
    internal static Person Who(string key) => Cast.TryGetValue(key, out var person) ? person : throw new KeyNotFoundException("Nobody is called " + key);
    internal static MailAddress Address(string key) => key == "team" ? Team : Who(key).Address;

    /// <summary>The signatures the practice owner's own messages carry, with their pictures. The employer's comes first.</summary>
    public static IReadOnlyList<(string Account, string Name, string Html, IReadOnlyList<(string Name, string ContentId, byte[] Png)> Pictures)> Signatures() =>
    [
        (Sam, "Northline", Letter.Branded(Who("sam")), [("logo.png", "logo@northline.example", Files.Logo()), ("divider.png", "divider@northline.example", Files.Divider())]),
        (Freelance, "Haddad Editing", $"<p style=\"margin:0\"><b>{Who("sam2").Address.Name}</b><br><span style=\"color:#595959\">{Who("sam2").Title}<br>{Who("sam2").Phone}</span></p>", [])
    ];

    /// <summary>What a picture on a reserved web address looks like here. It is drawn on this PC, always the same for the same address, and other addresses have none.</summary>
    public static byte[] Picture(Uri address) => Reserved.Allows("picture@" + address.IdnHost)
        ? Files.Picture(address.AbsoluteUri.Aggregate(7, (seed, c) => (seed * 31 + c) & 0xFFFFF))
        : throw new MailException(MailError.NotFound, "The practice mailbox has no pictures for real web addresses.");

    /// <summary>
    /// The picture a person of this world shows beside their mail. Two newsletters have a mark and two people a drawn figure, so the
    /// practice mailbox shows both kinds of circle: a picture, and initials for everybody else. All four are drawn on this PC.
    /// </summary>
    internal static byte[]? Portrait(string address) => Pictured.TryGetValue(address, out var who) ? portraits.GetOrAdd(who, Files.Portrait) : null;
    static readonly Dictionary<string, string> Pictured = new[] { "digest", "typenotes", "priya", "jonas" }.ToDictionary(who => Who(who).Address.Address, StringComparer.OrdinalIgnoreCase);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> portraits = new();

    /// <summary>Opens the practice world in this folder, building it first if the folder doesn't hold one yet.</summary>
    /// <param name="bulkMessages">Extra generated mail for load tests. Used only when the world is built.</param>
    public static async Task<ControlledService> CreateAsync(string directory, TimeProvider clock, int bulkMessages = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bulkMessages);
        var service = await Task.Run(() => ControlledService.Open(directory, clock)).ConfigureAwait(false);
        try
        {
            // One unit of work, so an interrupted build leaves an empty service behind and never half a world.
            await service.WriteAsync(w =>
            {
                if (w.Meta("world") == null) { Build(w, bulkMessages); w.SetMeta("world", "1"); }
                if (WithPersonal && w.Meta("personal") == null) { Settle(w); w.SetMeta("personal", "1"); }
                return 0;
            }, null, default).ConfigureAwait(false);
            return service;
        }
        catch { service.Dispose(); throw; }
    }

    static void Build(Work w, int bulkMessages)
    {
        var now = w.Now;
        foreach (var (key, person) in Cast)
            if (key != "oldmarcus" && !AtHome.Contains(key)) Mailboxes.Create(w, person, key switch { "sam" => "Northline Reporting", "sam2" => "Haddad Editing", _ => person.Address.Name }, key == "reports", key == "sam" ? ["sam@northline.example"] : []);
        w.SetMeta("owner", $"{Sam} {Reports} {Freelance}");
        Mailboxes.Grant(w, Reports, Sam, onBehalf: false);
        Mailboxes.Grant(w, Reports, Who("priya").Address.Address, onBehalf: true);
        Mailboxes.Grant(w, Who("omar").Address.Address, Sam, onBehalf: true);
        Mailboxes.Group(w, Team, Address("sam"), Address("omar"), Address("priya"), Address("tom"), Address("nadia"));
        Mailboxes.Group(w, Clients, Address("dana"), Address("faisal"), Address("elif"), Address("ingrid"), Address("gareth"));

        Dictionary<string, string> folders = [];
        var clients = Mailboxes.AddFolder(w, Sam, null, "Clients");
        foreach (var name in (string[])["Cove Energy", "Meridian Bank", "Harbour Logistics"]) folders[name] = Mailboxes.AddFolder(w, Sam, clients, name);
        foreach (var name in (string[])["Newsletters", "Admin"]) folders[name] = Mailboxes.AddFolder(w, Sam, null, name);

        Rules.Save(w, Sam, new("", "Newsletters", true, 1, new(From: "reportcraft.example"), null, new(MoveTo: folders["Newsletters"], Stop: true)));
        Rules.Save(w, Sam, new("", "Arabic from Leen", true, 2, new(From: "leen@qasim-translation.example"), new(SubjectContains: "invoice"), new(Category: "Arabic")));
        AutomaticAnswers.Set(w, Sam, new(AutoReplyMode.Off, null, null,
            "<p>I'm out of the office. For anything about proofs, please ask Tom Ellery. For text, ask Priya Raman.</p>",
            "<p>Thank you for your message. I'm out of the office and will reply when I'm back. For urgent questions, please write to reports@northline.example.</p>", ExternalAudience.Everyone));
        foreach (var key in (string[])["dana", "marcus", "helen", "faisal", "rania", "yusuf", "elif", "ben", "ingrid", "mats", "gareth", "sunita", "leen", "jonas", "rolf", "nina"]) People.Save(w, Sam, Who(key));
        foreach (var key in (string[])["bea", "otis", "leen"]) People.Save(w, Freelance, Who(key));

        var letters = Script.Load(now, home: false);
        List<(DateTimeOffset When, Action Happen)> days = [.. letters.Select(l => (l.When, (Action)(() => Post(w, l, folders)))), .. Meetings(w, now)];
        foreach (var (when, happen) in days.OrderBy(d => d.When))
        {
            w.Now = when.ToUniversalTime();
            happen();
            w.Follow();
        }
        w.Now = now;
        // Other people keep up with their mail. Only the last two days are still unread there.
        w.Run("UPDATE item SET unread=0 WHERE received<$1 AND mailbox NOT IN ($2, $3, $4)", now.AddDays(-2), Sam, Reports, Freelance);
        if (bulkMessages > 0) Bulk.Fill(w, Sam, [folders["Cove Energy"], folders["Meridian Bank"], folders["Harbour Logistics"]], bulkMessages);
        w.Now = now;
    }

    /// <summary>Adds the personal account beside the others. Their mail and folders stay as they are.</summary>
    static void Settle(Work w)
    {
        var now = w.Now;
        foreach (var key in AtHome) Mailboxes.Create(w, Who(key), key == "samp" ? "Personal" : Who(key).Address.Name);
        w.SetMeta("owner", w.Meta("owner") + " " + Personal);
        Dictionary<string, string> folders = new() { ["House"] = Mailboxes.AddFolder(w, Personal, null, "House") };
        foreach (var key in (string[])["maya", "bilal", "dentist"]) People.Save(w, Personal, Who(key));
        foreach (var letter in Script.Load(now, home: true).OrderBy(l => l.When)) { w.Now = letter.When.ToUniversalTime(); Post(w, letter, folders); }
        w.Now = now;
        w.Run("UPDATE item SET unread=0 WHERE received<$1 AND mailbox IN (SELECT mailbox FROM address WHERE address IN ($2, $3, $4, $5, $6, $7))", [now.AddDays(-2), .. AtHome.Skip(1).Select(k => (object?)Who(k).Address.Address)]);
    }

    static void Post(Work w, Scripted letter, Dictionary<string, string> folders)
    {
        letter.Mime = Script.Compose(letter);
        var from = Address(letter.From);
        var account = letter.From == "reports" ? Sam : from.Address;
        MailAddress[] People(string[] keys) => [.. keys.Select(Address)];
        var result = Delivery.Submit(w, new(account, letter.Id, from, People(letter.To), People(letter.Cc), People(letter.Bcc), letter.Mime, letter.Id, SharedMailbox: letter.From == "reports" ? Reports : null));
        if (result.Outcome != SubmitOutcome.Accepted) throw new InvalidOperationException($"The world script has a message that can't be sent: {letter.Id}. {result.Message}");

        // The owner's side of the story: what was read, flagged and filed.
        foreach (var key in w.Rows("SELECT mailbox, id FROM item WHERE internet_id=$1 AND mailbox IN ($2, $3, $4, $5)", r => new MessageKey(r.GetString(0), r.GetString(1)), letter.Id, Sam, Reports, Freelance, Personal))
        {
            if (letter.Option("unread") == null) Items.Set(w, key, "unread", false);
            if (letter.Option("flag") is { } days) Items.SetFlag(w, key, new(FlagState.Flagged, days.Length > 0 ? new DateTimeOffset(w.Now.ToOffset(Script.Dubai).Date.AddDays(int.Parse(days) + 1), Script.Dubai).AddHours(-7) : null));
            if (letter.Option("cat") is { } category) Items.Set(w, key, "categories", Work.Pack(category.Split('+')));
            var folder = letter.Option("junk") != null ? Mailboxes.Folder(w, key.Account, FolderKind.Junk) : letter.Option("deleted") != null ? Mailboxes.Folder(w, key.Account, FolderKind.Deleted)
                : letter.Option("folder") is { } name ? folders[name] : null;
            if (folder != null) Items.Set(w, key, "folder", folder);
        }
    }

    /// <summary>The calendar, arranged around the current week so that there's always something on.</summary>
    static IEnumerable<(DateTimeOffset, Action)> Meetings(Work w, DateTimeOffset now)
    {
        var today = now.ToOffset(Script.Dubai).Date;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        DateTimeOffset At(int day, int hour, int minute = 0, string zone = Zone) => Itip.AtWall(monday.AddDays(day).AddHours(hour).AddMinutes(minute), zone);
        DateTimeOffset Past(int days, int hour) => new DateTimeOffset(today.AddDays(-days).AddHours(hour), Script.Dubai) is var t && t < now ? t : now.AddMinutes(-5);
        CalendarEvent Plan(string who, string title, DateTimeOffset start, int minutes, string zone = Zone, string place = "", string? rule = null, string body = "", string? link = null, params string[] with) => new()
        {
            Account = Address(who).Address, Id = "", Uid = "", Title = title, Start = start, End = start.AddMinutes(minutes), TimeZone = zone, Location = place, RecurrenceRule = rule, BodyHtml = body, OnlineMeetingUrl = link,
            Attendees = [.. with.Select(p => new Attendee(Address(p.TrimEnd('?')), p.EndsWith('?'), ResponseStatus.NotResponded))]
        };
        CalendarEvent Save(CalendarEvent e, SeriesScope scope = SeriesScope.WholeSeries) => Calendars.Save(w, e, scope, e.Attendees.Count > 0);
        void Answer(string who, CalendarEvent e, ResponseStatus response, string? comment = null, (DateTimeOffset, DateTimeOffset)? proposed = null) => Calendars.Respond(w, Address(who).Address, e.Uid, null, response, comment, true, proposed);

        CalendarEvent design = null!, standup = null!, page = null!, site = null!, cover = null!, photo = null!;
        yield return (Past(50, 9), () => standup = Save(Plan("priya", "Northline stand-up", At(-49, 9, 30), 15, place: "Kitchen table", rule: "FREQ=WEEKLY;BYDAY=MO", with: ["sam", "tom", "nadia"])));
        yield return (Past(50, 10), () => Answer("sam", standup, ResponseStatus.Accepted));
        yield return (Past(46, 9), () => design = Save(Plan("sam", "Cove Energy | Weekly design call", At(-41, 14), 45, rule: "FREQ=WEEKLY;BYDAY=TU", body: "<p>Agenda: open comments, pictures, next proof.</p>",
            link: "https://meet.northline.example/join/cove-design-4417", with: ["dana", "marcus", "jonas?"])));
        yield return (Past(46, 11), () => Answer("dana", design, ResponseStatus.Accepted));
        yield return (Past(45, 10), () => Answer("marcus", design, ResponseStatus.Tentative, "I'll join when the market is quiet."));
        yield return (Past(9, 10), () => page = Save(Plan("faisal", "Meridian Bank | AR26 | Page turn", At(2, 11), 90, place: "Meridian Tower, room 12", body: "<p>Printed proofs will be on the table.</p>", with: ["sam", "rania", "leen?"])));
        yield return (Past(9, 12), () => Answer("sam", page, ResponseStatus.Accepted));
        yield return (Past(8, 15), () => site = Save(Plan("gareth", "Tarn Water | Site call", At(9, 10, zone: London), 60, London, rule: null, link: "https://meet.tarnwater.example/j/88213", with: ["sam", "sunita"])));
        yield return (Past(7, 9), () => Answer("sam", site, ResponseStatus.Tentative));
        yield return (Past(7, 11), () => cover = Save(Plan("sam", "Tarn Water | Cover review", At(3, 10), 30, with: ["nadia", "jonas"])));
        yield return (Past(6, 13), () => Answer("jonas", cover, ResponseStatus.Tentative, "I'm on a train until noon. Could we do 14:00?", (At(3, 14), At(3, 14, 30))));
        yield return (Past(6, 14), () => photo = Save(Plan("ingrid", "Solaria Foods | Photo review", At(4, 13), 45, with: ["sam", "mats"])));
        yield return (Past(5, 9), () => Calendars.Cancel(w, photo.Account, photo.Id, null, SeriesScope.WholeSeries, true, "We've agreed on the pictures by mail, so there's no need to meet."));
        yield return (Past(4, 16), () => Save(design with { Occurrence = At(8, 14), Start = At(8, 15), End = At(8, 15, 45), Attendees = design.Attendees }, SeriesScope.ThisOccurrence));
        yield return (Past(2, 11), () =>
        {
            Save(Plan("rania", "Meridian Bank | AR26 | Sign-off meeting", At(10, 12), 60, place: "Meridian Tower, room 3", body: "<p>نلتقي لاعتماد النسخة النهائية.</p><p>We'll sign off both languages together.</p>", with: ["sam", "faisal"]));
            w.Follow();
        });
        yield return (Past(12, 8), () =>
        {
            foreach (var own in (CalendarEvent[])
            [
                Plan("sam", "Focus time: Cove proof", At(1, 9), 120), Plan("sam", "Lunch with Omar", At(3, 12, 30), 60, place: "The corner place"), Plan("sam", "Dentist", At(8, 8, 30), 45) with { Private = true },
                Plan("sam", "Read Harbour proof", At(4, 9), 90) with { ShowAs = BusyStatus.Tentative }, Plan("sam", "Leen on leave", At(10, 0), 1440) with { AllDay = true, ShowAs = BusyStatus.Free, ReminderMinutes = null },
                Plan("sam", "Paper order to Halden", At(7, 16), 15), Plan("priya", "Dentist", At(3, 9), 105) with { Private = true, ShowAs = BusyStatus.OutOfOffice },
                Plan("sam2", "Workshop: tables and numbers", At(11, 17), 90)
            ]) Save(own);
        });
    }
}
