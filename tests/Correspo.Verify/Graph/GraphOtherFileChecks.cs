using System.Net;
using System.Text.Json.Nodes;
using static Correspo.Verify.GraphOtherCalendarChecks;
using static Correspo.Verify.OtherLab;

namespace Correspo.Verify;

/// <summary>Files on a meeting, its options, who answered, and passing an invitation on.</summary>
sealed class GraphOtherFileChecks : IChecks
{
    const string Dubai = "Asia/Dubai", Bob = "bob@cove.example", Eve = "eve@north.example";
    static readonly DateTime Day = new(2026, 3, 10, 14, 0, 0);
    public string Area => "Microsoft meeting files";
    public int Minimum => 34;

    public async Task RunAsync(Suite s)
    {
        await Attaching(s);
        await Interrupted(s);
        await Options(s);
        await Tracking(s);
        await Forwarding(s);
    }

    static string Told(OtherLab lab) { var all = string.Join(", ", lab.Graph.Mails); lab.Graph.Mails.Clear(); return all; }
    static void Heal(OtherLab lab) { lab.Graph.Trouble = _ => Mishap.None; lab.Graph.Refuse = _ => null; }
    static byte[] Bytes(int size) { var all = new byte[size]; for (int i = 0; i < size; i++) all[i] = (byte)(i * 31 >> 3); return all; }
    static EventFile New(string name, int size) { var content = Bytes(size); return new("", name, "application/pdf", size) { Open = () => new MemoryStream(content) }; }
    static Task<CalendarEvent> Now(OtherLab lab, CalendarEvent e) => lab.Calendar.EventByUidAsync("ann", e.Uid, null, default)!;

    static async Task Attaching(Suite s)
    {
        var lab = new OtherLab(); var plan = Plan("Review", Day, 45, Dubai, null, Bob, Eve) with { BodyHtml = "<p>Agenda</p>", OnlineMeetingUrl = "" };
        var saved = await Save(lab, plan with { Files = [New("Plan.pdf", 5000), New("Film.mp4", (7 << 20) + 11)] }, true);
        s.Equal($"invite {Bob}, invite {Eve}", Told(lab), "a meeting with files invites each person once");
        s.Equal(("Plan.pdf, Film.mp4", "Plan.pdf, Film.mp4"), (lab.Graph.Carried[Bob], lab.Graph.Carried[Eve]), "and only when all the files are on it");
        s.Equal((0, "attendees body"), (lab.Graph.Requests.First(r => r.Method == "POST").Body!["attendees"]?.AsArray().Count ?? 0, string.Join(' ', lab.Graph.Last("PATCH", "").Body!.Select(p => p.Key).Order(StringComparer.Ordinal))), "it is made for the organiser alone, and the people come with the description");
        s.Check(lab.Graph.Last("PATCH", "").Body!["body"]!["content"]!.GetValue<string>().Contains("teams.example/join"), "the joining details Microsoft wrote stay in the description");
        s.Check(lab.Graph.UploadsClean && lab.Graph.LargestPiece is > 1 << 20 and < 4 << 20, "a large file goes up in order, in pieces of less than 4 MB, without a second sign-in");
        s.Equal((1, 1), (lab.Graph.Count("POST", "createUploadSession"), lab.Graph.Requests.Count(r => r.Method == "POST" && r.Path.EndsWith("/attachments"))), "a small one goes up in one request");
        s.Check(saved.HasFiles, "the saved meeting shows that it has files");
        var files = await lab.Calendar.EventFilesAsync(saved, default);
        s.Equal("Plan.pdf application/pdf, Film.mp4 application/pdf", string.Join(", ", files.Select(f => f.Name + " " + f.ContentType)), "its files are listed");
        s.Check((await lab.Calendar.EventFileAsync(saved, files[1], default)).AsSpan().SequenceEqual(Bytes((7 << 20) + 11)), "and come back byte for byte");

        saved = await Now(lab, saved); int patches = lab.Graph.Count("PATCH", "");
        await Save(lab, saved with { Files = files }, true);
        s.Equal(("", patches), (Told(lab), lab.Graph.Count("PATCH", "")), "saving the same files again tells nobody");
        await Save(lab, saved with { Files = null, ReminderMinutes = 30 });
        s.Equal(2, lab.Graph.Files.Values.Single().Count, "a save that says nothing about files leaves them there");
        s.Check((await Refusal(() => Save(lab, saved with { Files = [files[0]] }))).StartsWith("NotSupported"), "taking a file away in silence is refused, like every change to a meeting");
        await Save(lab, saved with { Files = [files[0], New("Notes.txt", 10)] }, true);
        s.Equal(($"update {Bob}, update {Eve}", "Plan.pdf, Notes.txt"), (Told(lab), lab.Graph.Carried[Bob]), "new files and those taken away reach everyone in one update");
        saved = await Now(lab, saved);
        await Save(lab, saved with { Attendees = [.. saved.Attendees, new(new("Kim", "kim@north.example"), false, ResponseStatus.None)] }, true);
        s.Equal("Plan.pdf, Notes.txt", lab.Graph.Carried["kim@north.example"], "somebody invited later gets the files too"); Told(lab);
        s.Check((await Refusal(() => Save(lab, plan with { Uid = "x@cove.example", Files = [new("", "Huge.iso", "", 151L << 20)] }))).StartsWith("TooLarge"), "a file that is too large is refused before anything is sent");

        var alone = await Save(lab, Plan("Alone", Day, 30, Dubai) with { Files = [New("Mine.txt", 40)] });
        s.Equal(("", 1), (Told(lab), (await lab.Calendar.EventFilesAsync(alone, default)).Count), "an event without people takes files as well");
    }

    static async Task Interrupted(Suite s)
    {
        var plan = Plan("Review", Day, 45, Dubai, null, Bob) with { BodyHtml = "<p>Agenda</p>" };
        CalendarEvent With() => plan with { Files = [New("One.pdf", 900), New("Two.pdf", (4 << 20) + 5)] };

        var lab = new OtherLab(); var wanted = With(); lab.Graph.Trouble = a => a.Method == "PUT" ? Mishap.Gone : Mishap.None; bool begun = false; string why = "";
        try { await Save(lab, wanted, true); } catch (MailException ex) { (begun, why) = (ex.Begun, ex.Message); }
        s.Check(begun && why.Contains("nobody has been invited yet") && why.Contains("Two.pdf"), "when a file can't go up, it is said that nobody was invited and which file it was: " + why);
        s.Equal(("", 1), (Told(lab), lab.Graph.Events.Count), "and nobody was"); Heal(lab);
        await Save(lab, wanted, true);
        s.Equal(($"invite {Bob}", 1, "One.pdf, Two.pdf"), (Told(lab), lab.Graph.Events.Count, lab.Graph.Carried[Bob]), "sending again goes on from there, without a second event or a file twice");

        lab = new(); wanted = With(); lab.Graph.Trouble = a => a.Method == "POST" && a.Path.EndsWith("/attachments") || a.Method == "PUT" && lab.Graph.Requests.Count(r => r.Method == "PUT") == 2 ? Mishap.After : Mishap.None;
        await Save(lab, wanted, true); s.Equal(($"invite {Bob}", "One.pdf, Two.pdf"), (Told(lab), lab.Graph.Carried[Bob]), "files whose answers were lost are found and not added twice");

        lab = new(); wanted = With(); lab.Graph.Refuse = a => a.Method == "PATCH" ? HttpStatusCode.BadRequest : null;
        s.Check((await Refusal(() => Save(lab, wanted, true))).Contains("nobody has been invited yet"), "when the people are refused, that is said too"); Heal(lab);
        await Save(lab, wanted, true); s.Equal(($"invite {Bob}", "One.pdf, Two.pdf"), (Told(lab), lab.Graph.Carried[Bob]), "and the next attempt invites them, with the files");

        // The files of a meeting that stands change, and the word to its people is lost before it left.
        lab = new(); var e = await Save(lab, plan, true); Told(lab); e = await Now(lab, e); wanted = e with { Files = [New("Late.pdf", 700)] }; lab.Graph.Trouble = a => a.Method == "PATCH" ? Mishap.Gone : Mishap.None;
        s.Check(!(await Refusal(() => Save(lab, wanted, true))).StartsWith("none"), "an update that never arrived isn't called done"); s.Equal("", Told(lab), "nobody has heard of the file yet"); Heal(lab);
        await Save(lab, wanted, true); s.Equal(($"update {Bob}", "Late.pdf"), (Told(lab), lab.Graph.Carried[Bob]), "sending again tells them, although the file is there already");
        await Save(lab, wanted, true); s.Equal("", Told(lab), "and only once");
        lab.Graph.Trouble = a => a.Method == "PATCH" ? Mishap.After : Mishap.None; var more = await Now(lab, e); var have = await lab.Calendar.EventFilesAsync(more, default);
        await Save(lab, more with { Files = [.. have, New("Later.pdf", 700)] }, true); s.Equal(($"update {Bob}", "Late.pdf, Later.pdf"), (Told(lab), lab.Graph.Carried[Bob]), "an update that did arrive isn't sent twice when only its answer was lost");
    }

    static async Task Options(Suite s)
    {
        var lab = new OtherLab(); var plain = await Save(lab, Plan("Plain", Day, 30, Dubai, null, Bob), true); var first = lab.Graph.Last("POST", "me/events").Body!;
        s.Check(!first.ContainsKey("hideAttendees") && !first.ContainsKey("responseRequested") && !first.ContainsKey("allowNewTimeProposals") && !first.ContainsKey("categories"), "a meeting with the usual options says nothing about them");
        s.Equal((false, true, true), (plain.HideAttendees, plain.RequestResponses, plain.AllowProposals), "and they are read as usual");
        var e = await Save(lab, Plan("Quiet", Day, 30, Dubai, null, Bob) with { HideAttendees = true, RequestResponses = false, AllowProposals = false, Categories = ["Blue"] }, true); e = await Now(lab, e);
        s.Equal((true, false, false, "Blue"), (e.HideAttendees, e.RequestResponses, e.AllowProposals, string.Join(' ', e.Categories)), "hidden attendees, no answers, no proposals and a category are kept"); Told(lab);
        await Save(lab, e with { Categories = ["Red"] }); s.Equal(("", "categories"), (Told(lab), string.Join(' ', lab.Graph.Last("PATCH", "").Body!.Select(p => p.Key))), "a category is the user's own and tells nobody");
        await Save(lab, e with { Categories = ["Red"], HideAttendees = false, RequestResponses = true }, true); s.Equal($"update {Bob}", Told(lab), "the other options are part of the meeting");
        s.Check((lab.Calendar.Abilities & MeetingAbility.RefuseProposalsLater) == 0, "whether times may be proposed is settled when the meeting is made, and the window is told so");
    }

    static async Task Tracking(Suite s)
    {
        var lab = new OtherLab(); var e = await Save(lab, Plan("Review", Day, 45, Dubai, null, Bob, Eve), true); var people = lab.Graph.Events.Values.Single()["attendees"]!.AsArray();
        people[0]!["status"] = new JsonObject { ["response"] = "tentativelyAccepted", ["time"] = "2026-03-02T09:30:00Z" }; people[1]!["status"] = new JsonObject { ["response"] = "none", ["time"] = "0001-01-01T00:00:00Z" };
        people[0]!["proposedNewTime"] = new JsonObject { ["start"] = Time("2026-03-11T06:00:00", "UTC"), ["end"] = Time("2026-03-11T06:45:00", "UTC") };
        e = await Now(lab, e); var (bob, eve) = (e.Attendees[0], e.Attendees[1]);
        s.Equal((ResponseStatus.Tentative, new DateTimeOffset(2026, 3, 2, 9, 30, 0, TimeSpan.Zero)), (bob.Status, bob.Answered), "the organiser sees who answered and when");
        s.Equal((new DateTimeOffset(2026, 3, 11, 10, 0, 0, TimeSpan.FromHours(4)), TimeSpan.FromMinutes(45)), (bob.Proposed!.Start, bob.Proposed.End - bob.Proposed.Start), "and the time they proposed");
        s.Equal((null, null), (eve.Answered, eve.Proposed), "somebody who hasn't answered has neither");
    }

    static async Task Forwarding(Suite s)
    {
        var lab = new OtherLab(); var e = await Save(lab, Plan("Review", Day, 45, Dubai, null, Bob), true); Told(lab);
        await lab.Calendar.ForwardEventAsync(e, SeriesScope.WholeSeries, [new("Eve", Eve)], "Please join", default);
        s.Equal($"invite {Eve}, comment: Please join", Told(lab), "an invitation is passed on with its comment");
        lab.Graph.Trouble = a => a.Method == "POST" ? Mishap.After : Mishap.None; int before = lab.Graph.Count("POST", "/forward");
        s.Check((await Refusal(() => lab.Calendar.ForwardEventAsync(e, SeriesScope.WholeSeries, [new("Kim", "kim@north.example")], null, default))).StartsWith("Timeout: It isn't certain"), "a forward whose answer was lost says that it isn't certain");
        s.Equal(before + 1, lab.Graph.Count("POST", "/forward"), "and isn't repeated by itself"); Heal(lab);
        s.Check((await Refusal(() => lab.Calendar.ForwardEventAsync(e, SeriesScope.WholeSeries, [], null, default))).StartsWith("Invalid"), "a forward needs somebody to go to");
    }
}
