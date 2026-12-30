using System.Net.Http;
using System.Text.Json.Nodes;
using Correspo.Graph;
using Fakes = Correspo.Verify.GraphMail;

namespace Correspo.Verify;

/// <summary>One address for the two halves of the stand-in for Microsoft.</summary>
sealed class FrontGraph(Fakes.FakeGraph mail, FakeGraphOther other) : HttpMessageHandler
{
    readonly HttpMessageInvoker letters = new(mail, false), rest = new(other, false);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        string path = request.RequestUri!.AbsolutePath; bool ours = request.RequestUri.Host != "graph.microsoft.com" || path.Contains("/$batch") || path.Contains("/me/messages") || path.Contains("/me/mailFolders") && !path.Contains("messageRules");
        return (ours ? letters : rest).SendAsync(request, cancel);
    }
}

/// <summary>Mail, calendar, people, rules and profile behind one sign-in, as the app uses them.</summary>
sealed class GraphJoinedChecks : IChecks
{
    public string Area => "Microsoft as one connection";
    public int Minimum => 10;
    public int Order => 47;

    public async Task RunAsync(Suite suite)
    {
        var time = new Fakes.TestClock(DateTimeOffset.UtcNow); var mail = new Fakes.FakeGraph(time) { Secret = "practice" }; var other = new FakeGraphOther { Me = new JsonObject { ["id"] = "1", ["givenName"] = "Mira", ["surname"] = "Haddad", ["jobTitle"] = "Editor", ["mobilePhone"] = "+000 1", ["mail"] = "mira@cove.example" } };
        Account owner = new("m1", "Mira", new("Mira Haddad", "mira@cove.example"), [new(new("Mira Haddad", "mira@cove.example"), true)]); int told = 0;
        var provider = new GraphProvider(owner, new OtherSignIn(), TimeProvider.System, new FrontGraph(mail, other), TimeSpan.FromMilliseconds(40)); provider.Changed += _ => Interlocked.Increment(ref told);
        // Sending later has no interface of its own: the time goes along with the email. "Graph mail · sending later" proves it.
        foreach (var (need, there) in new[] { (Capability.Calendar, provider is ICalendar), (Capability.Directory, provider is IDirectory), (Capability.Rules, provider is IMailRules), (Capability.AutomaticReplies, provider is IAutomaticReplies), (Capability.Recall, typeof(IRecall).IsAssignableFrom(typeof(GraphProvider))), (Capability.SendLater, true) })
            suite.Equal(there, (provider.Info.Capabilities & need) == need, $"what it says it can do is what it has: {need}");
        var me = await provider.ProfileAsync("m1", default); suite.Equal("Mira Haddad|Editor|+000 1|mira@cove.example", $"{me.Name}|{me.Title}|{me.Mobile}|{me.Address}", "the directory gives the details for a company signature");
        await Task.Delay(700); suite.Equal(0, other.Count("GET", "calendarView"), "the calendar isn't asked for while nobody has looked at it");
        var from = DateTimeOffset.UtcNow.Date; await provider.EventsAsync("m1", from, from.AddDays(7), default); await Until(() => other.Count("GET", "calendarView") >= 4); int quiet = told; suite.Equal(0, quiet, "a calendar that stays the same is no news");
        var made = await provider.SaveEventAsync(new CalendarEvent { Account = "m1", Id = "", Uid = Guid.NewGuid().ToString("N"), Title = "Page turn", Start = DateTimeOffset.UtcNow.AddHours(2), End = DateTimeOffset.UtcNow.AddHours(3), TimeZone = "UTC", Organizer = owner.Address, MyResponse = ResponseStatus.Organizer }, SeriesScope.WholeSeries, false, default);
        suite.Check(made.Id.Length > 0 && await Until(() => told > quiet), "a meeting that wasn't there before is noticed", $"{other.Events.Count} events, asked {other.Count("GET", "calendarView")} times, last {other.Last("GET", "calendarView").Query}"); int asked = other.Count("GET", "calendarView"); await Until(() => other.Count("GET", "calendarView") > asked + 1); int now = told; await Task.Delay(900); suite.Equal(now, told, "and noticed once");
        await provider.DisposeAsync(); await Task.Delay(100); asked = other.Count("GET", "calendarView"); await Task.Delay(900); suite.Equal(asked, other.Count("GET", "calendarView"), "a closed mailbox asks nothing any more");
        static async Task<bool> Until(Func<bool> so) { var end = DateTime.UtcNow.AddSeconds(6 * Suite.Patience); while (!so() && DateTime.UtcNow < end) await Task.Delay(20); return so(); }
    }
}
