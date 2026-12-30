using System.Net;
using System.Net.Http;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Senders who may not be who they seem, and mailing lists somebody wants to leave.</summary>
sealed class SenderChecks : IChecks
{
    public string Area => "Senders and mailing lists";
    public int Minimum => 45;
    public int Order => 46;
    sealed class Stand(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler { public List<string> Got { get; } = []; protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken cancel) { Got.Add($"{r.Method} {r.RequestUri} {(r.Content == null ? "" : await r.Content.ReadAsStringAsync(cancel))} cookies:{r.Headers.Contains("Cookie")}"); return answer(r); } }

    public async Task RunAsync(Suite suite)
    {
        Ways(suite); Shapes(suite); await using var w = await World.OpenAsync(suite, "senders", prefs: p => p.Theme = "Light"); await w.IndexedAsync(); await KnownAsync(suite, w); await LeaveAsync(suite, w);
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    static void Ways(Suite suite)
    {
        static string Of(string h) => Unsubscribe.Of(h) is { } w ? $"{w.Web} {w.AtOnce} {w.Mail}" : "none"; const string post = "\r\nList-Unsubscribe-Post: List-Unsubscribe=One-Click";
        foreach (var (headers, want, says) in new[]
        {
            ("Subject: Hello\r\nFrom: a@b.example", "none", "An email from no list offers nothing"), ("", "none", "nor does one without headers"),
            ("List-Unsubscribe: <https://list.example/u?x=1&y=2>", "https://list.example/u?x=1&y=2 False ", "A page is found"), ("list-unsubscribe: <https://list.example/u>" + post, "https://list.example/u True ", "One that takes the wish itself is known by its second line"),
            ("List-Unsubscribe: <mailto:leave@list.example?subject=stop>,\r\n <https://list.example/a/very/long\r\n /way>" + post, "https://list.example/a/very/long/way True mailto:leave@list.example?subject=stop", "Both ways are read, also over several lines and with a break inside"),
            ("List-Unsubscribe: <http://list.example/u>" + post, "http://list.example/u False ", "Without encryption nothing is sent by itself"), ("List-Unsubscribe: <mailto:leave@list.example>" + post, " False mailto:leave@list.example", "An address alone is a way too"),
            ("List-Unsubscribe: <http://a.example/>, <https://b.example/>", "https://b.example/ False ", "The encrypted page goes first"), ("List-Unsubscribe: https://list.example/u", "none", "What isn't written by the rule is passed over"),
            ("List-Unsubscribe: <javascript:alert(1)>, <file:///c:/windows/x>, <ftp://a.example>, <\\\\server\\share>, <mailto:>", "none", "Anything but a web page and an address is refused"), ("List-Unsubscribe: <https://user:word@list.example/u>", "none", "and so is a page with a name and password in it"),
            ("X-Note: List-Unsubscribe: <https://list.example/u>", "none", "A line that only speaks of it isn't one"), ("List-Unsubscribe: " + new string('<', 60000) + new string('>', 60000), "none", "Nonsense of any length does no harm"),
            ("List-Unsubscribe: <https://list.example/u>\r\nList-Unsubscribe-Post: something else", "https://list.example/u False ", "A second line with other words counts for nothing")
        }) suite.Equal(want, Of(headers), says);
    }
    static void Shapes(Suite suite)
    {
        foreach (var (a, b) in new[] { ("northline.example", "northIine.example".ToLowerInvariant()), ("northline.example", "northl1ne.example"), ("meridian.example", "rneridian.example"), ("northline.example", "northlne.example"), ("northline.example", "nortlhine.example"), ("northline.example", "northlline.example"), ("wolfwood.example", "vvolfwood.example"), ("northline.example", "nоrthline.example"), ("northline.example", new System.Globalization.IdnMapping().GetAscii("nоrthline.example")) })
            suite.Check(Familiar.Alike(a, b), $"{b} looks like {a}");
        foreach (var (a, b) in new[] { ("northline.example", "northline.example"), ("northline.example", "mail.northline.example"), ("northline.example", "southline.example"), ("cove.co.uk", "dove.co.uk"), ("cove.example", "dove.example"), ("northline.ae", "northline.sa"), ("server01.example", "server02.example"), ("northline.example", "quayside.example"), ("northline.example", ""), ("", ""), ("x", "y") })
            suite.Check(!Familiar.Alike(a, b), $"“{b}” isn't taken for “{a}”");
        suite.Check(Familiar.Words("Haddad, Nora").SequenceEqual(Familiar.Words("Nora HADDAD (Northline)")) && Familiar.Words("nora@northline.example").Length == 0, "A name is the same the other way round and with a firm behind it, and an address is no name");
    }

    static async Task KnownAsync(Suite suite, World w)
    {
        var box = w.Desk.Work.Mailbox; var main = w.Main; var now = w.Clock.GetUtcNow();
        MessageHeader From(string name, string address) => new() { Key = new(Mail.Sam, "x"), FolderId = "inbox", From = new(name, address), Received = now, Sent = now }; async Task<string> Ask(string name, string address) => await box.UnfamiliarAsync(From(name, address), default) is { } u ? $"{u.Known.Name}|{u.Known.Address}|{u.Alike}" : "nothing";
        suite.Equal("Dana Whitfield|dana.whitfield@cove.example|False", await Ask("Dana Whitfield", "dana.whitfield@post.example"), "Somebody the user has written to is known, and another address under that name stands out"); suite.Equal("Dana Whitfield|dana.whitfield@cove.example|False", await Ask("Whitfield, Dana (Cove)", "ceo.office@post.example"), "also with the name turned round");
        suite.Equal("nothing", await Ask("Dana Whitfield", "dana.whitfield@cove.example"), "The address that is known says nothing"); suite.Equal("nothing", await Ask("Dana Whitfield", "d.whitfield@cove.example"), "nor does another one in the same organisation"); suite.Equal("nothing", await Ask("Dana", "dana@post.example"), "A first name alone is too little"); suite.Equal("nothing", await Ask("Dana Whitfield via Planning", "planning@post.example"), "A service that writes for somebody has its own name"); suite.Equal("nothing", await Ask("Someone Else", "someone@post.example"), "A stranger is only a stranger");
        suite.Check((await Ask("Accounts", "accounts@northllne.example")).EndsWith("northline.example|True"), "A domain that looks like the user's own stands out under any name", await Ask("Accounts", "accounts@northllne.example")); suite.Equal("nothing", await Ask("Sam Haddad", Mail.Freelance), "The user's own second address is no surprise");
        var clock = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 50; i++) await Ask("Dana Whitfield", "dana.whitfield@post.example"); suite.Check(clock.ElapsedMilliseconds / 50.0 < 25, "The question takes no time that anybody notices", $"{clock.ElapsedMilliseconds / 50.0:0.0} ms"); suite.Metric("asking who a sender may be taken for", $"{clock.ElapsedMilliseconds / 50.0:0.0} ms");

        // On screen. The practice service has mailboxes that Sam has never heard from.
        string stranger = w.Service.AccountIds.First(a => !a.EndsWith("@cove.example") && !a.EndsWith("@northline.example") && !a.StartsWith("sam@") && !main.Rows.Any(r => r.Header.From.Same(a) || r.Header.To.Any(p => p.Same(a))));
        await w.DeliverAsync(stranger, Mail.Sam, "Change of our bank details", "<p>Please use the new account from today.</p>", name: "Dana Whitfield"); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Change of our bank details"), "the email", 20);
        await main.OpenAsync(main.Row(h => h.Subject == "Change of our bank details", "the email")); Button? Fine() => World.All<Button>(main.Reader).FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Bar.I know this address" && b.IsVisible);
        suite.Check(await World.SoonAsync(() => Fine() != null) && World.All<TextBlock>(main.Reader).Any(t => t.IsVisible && t.Text.Contains("You know Dana Whitfield as dana.whitfield@cove.example")), "The line stands above the email and names both addresses");
        World.Shot(main, Path.Combine(suite.Evidence, "senders-known.png")); World.Click(Fine()!); await World.SettleAsync(200); suite.Check(Fine() == null && w.Desk.Pref.KnownSenders.Contains(stranger), "One press says that the address is fine, and the line goes");
        await main.OpenAsync(main.Row(h => h.From.Same(Mail.Jonas), "an email from Jonas")); suite.Check(!await World.SoonAsync(() => Fine() != null, 1.5), "An email from somebody who always writes has no line"); await main.OpenAsync(main.Row(h => h.Subject == "Change of our bank details", "the email")); await World.SettleAsync(500); suite.Check(Fine() == null, "and it doesn't come back for that sender");
        var p = w.Desk.Pref.Clone(); p.KnownSenders.Clear(); p.WatchSenders = false; w.Desk.ApplyPreferences(p); await main.OpenAsync(main.Row(h => h.From.Same(Mail.Jonas), "an email from Jonas")); await main.OpenAsync(main.Row(h => h.Subject == "Change of our bank details", "the email")); await World.SettleAsync(500); suite.Check(Fine() == null, "Switched off, it says nothing");
    }

    static async Task LeaveAsync(Suite suite, World w)
    {
        var main = w.Main; string said = "", title = "", text = ""; w.Desk.Noticed += n => said = n.Text; int answer = 1; Dialog.Answer = (t, _) => { title = t; return answer; }; Button? Leave() => World.All<Button>(main.Reader).FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Bar.Unsubscribe" && b.IsVisible);
        try
        {
            var news = main.Row(h => h.Subject.StartsWith("ReportCraft"), "the newsletter"); await main.OpenAsync(news); suite.Check(await World.SoonAsync(() => Leave() != null), "A newsletter has a small line with the way out"); World.Click(Leave()!); await World.SettleAsync(200); suite.Check(said.Contains("reportcraft.example/unsubscribe"), "A list with only a page leads to that page", said);
            var way = new Unsubscribe.Way(new("https://list.example/u?x=1"), true, null); var stand = new Stand(_ => new(HttpStatusCode.OK)); Unsubscribe.Server = stand;
            suite.Check(await Unsubscribe.RunAsync(main, news.Row, way) == null && stand.Got.Count == 0 && title.Contains("Unsubscribe"), "Nothing is sent when the answer is no", title); answer = 0; suite.Check(await Unsubscribe.RunAsync(main, news.Row, way) == true, "With yes the list is told"); suite.Equal("POST https://list.example/u?x=1 List-Unsubscribe=One-Click cookies:False", string.Join(" / ", stand.Got), "It gets the one agreed line and nothing about the user"); suite.Check(said.Contains("told to stop"), "and that is said", said);
            Unsubscribe.Server = new Stand(_ => new(HttpStatusCode.NotFound)); suite.Check(await Unsubscribe.RunAsync(main, news.Row, way) == false && said.Contains("didn't accept"), "A list that refuses is not called done", said); Unsubscribe.Server = new Stand(_ => new(HttpStatusCode.Found) { Headers = { Location = new("https://elsewhere.example/") } }); suite.Check(await Unsubscribe.RunAsync(main, news.Row, way) == false, "nor is one that sends on to another place");
            Unsubscribe.Server = null; suite.Check(await Unsubscribe.RunAsync(main, news.Row, way) == false, "Without a stand-in a check reaches nobody");
            suite.Check(w.Desk.Work.Folder(news.Key.Account, FolderKind.Junk) is { } junk && await JunkAsync(junk.Id), "In junk mail the way out isn't offered");
            await Unsubscribe.RunAsync(main, news.Row, new(null, false, "mailto:leave@list.example?subject=stop")); var v = await main.ComposerAsync(); suite.Check(v.Draft!.To.Single().Address == "leave@list.example" && v.Draft.Subject == "stop" && v.Draft.Account == news.Key.Account, "By email a draft is written from the address the list knows, and waits for Send", said);
            async Task<bool> JunkAsync(string folder) { await main.OpenAsync(news); await Commands.RunAsync(main, MailCommand.Junk, main.Chosen); await World.SettleAsync(800); var row = (await w.Desk.Work.Mailbox.ListAsync(ListScope.Folder(news.Key.Account, folder), BoxFilter.All, default)).Rows.First(r => r.Header.Subject.StartsWith("ReportCraft")); await main.Reader.ShowAsync(row); await World.SettleAsync(400); return Leave() == null; }
        }
        finally { Dialog.Answer = null; Unsubscribe.Server = null; _ = text; }
    }
}
