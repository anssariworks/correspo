using Correspo.Graph;
using static Correspo.Verify.GraphMail.World;

namespace Correspo.Verify.GraphMail;

/// <summary>Recalls as Microsoft 365 takes them, and as a mailbox answers that doesn't know the request yet.</summary>
public sealed class GraphRecallChecks : IChecks
{
    public string Area => "Graph mail · recall";
    public int Minimum => 24;

    public async Task RunAsync(Suite suite)
    {
        await TakenAsync(suite);
        foreach (var no in new[] { (404, "ResourceNotFound", "Resource not found for the segment 'recall'."), (400, "BadRequest", "Resource not found for the segment 'recall'.") }) await UnknownAsync(suite, no);
        await RefusedAsync(suite);
        await PersonalAsync(suite);
    }

    static Item Sent(World world, string subject = "Draft figures", string folder = "sentitems", string? link = "https://outlook.office365.com/owa/?ItemID=practice", Action<Item>? with = null) =>
        world.Mail(subject, folder, Mira, [Omar], with: i => { i.Fields["webLink"] = link; with?.Invoke(i); });

    static async Task TakenAsync(Suite suite)
    {
        await using var world = new World(directory: suite.Folder("graph-recall")); var provider = world.Provider; var sent = Sent(world); var key = world.Key(sent);
        suite.Check(provider.Info.Can(Capability.Recall) && provider is { RecallsReadByChoice: false, RecallReportsByMail: true }, "A work account can recall, without a choice about read copies, and the results come by mail");
        suite.Check(await world.Run(provider.RecallObstacleAsync(key, None)) == null && await world.Run(provider.RecallStatusAsync(key, None)) == null, "Nothing stands in the way of a first recall");
        var before = world.Clock.GetUtcNow(); var status = await world.Run(provider.RecallAsync(key, true, None));
        suite.Check(world.Graph.Recalled.SequenceEqual([sent.Lasting]) && world.Graph.All("POST", ".+/recall") is [{ Body: null } asked] && asked.Path.StartsWith("beta/me/mailFolders/sentitems/messages/"), "The request goes to Microsoft's preview address, once and without a body");
        suite.Check(status is { ByMail: true, Finished: true, Recipients.Count: 0 } && status.Requested >= before && status.Requested <= world.Clock.GetUtcNow() && status.Original == key, "What is known afterwards is that it was requested, and nothing about the recipients is made up");
        suite.Check(await world.Run(provider.RecallObstacleAsync(key, None)) is { } again && again.Contains("already requested"), "It isn't requested twice");
        await world.RestartAsync(); provider = world.Provider;
        suite.Check(await world.Run(provider.RecallStatusAsync(key, None)) is { ByMail: true } kept && kept.Requested == status.Requested, "That it was requested is remembered after a restart");
        suite.Check(await world.Fails(() => provider.RecallAsync(key, false, None)) is { Error: MailError.Rejected } && world.Graph.Recalled.Count == 1, "Asking past the obstacle requests nothing either");
        world.Clock.Advance(TimeSpan.FromHours(25));
        suite.Check(await world.Run(provider.RecallObstacleAsync(key, None)) == null, "After a day, when Microsoft has stopped trying, it can be asked for again");

        async Task Blocked(Item item, string words, string id) { var why = await world.Run(provider.RecallObstacleAsync(world.Key(item), None)); suite.Check(why?.Contains(words) == true, id, why); }
        await Blocked(Sent(world, "Moved", "archive"), "only what is in Sent Items", "A message that was moved away has to be in Sent Items");
        await Blocked(world.Mail("Unsent", "drafts", draft: true), "hasn't been sent yet", "A draft can't be recalled");
        await Blocked(Sent(world, "Meeting", with: i => { i.Extra["String 0x001A"] = "IPM.Schedule.Meeting.Request"; i.Fields["@odata.type"] = "#microsoft.graph.eventMessageRequest"; }), "Cancel or update the meeting", "An invitation points to the meeting instead");
        var gone = Sent(world, "Gone"); world.Graph.Destroy(gone); await Blocked(gone, "no longer in the mailbox", "A message that is gone is named as that");
        suite.Check(world.Graph is { Recalled.Count: 1, Offences.Count: 0 }, "None of these questions requested anything", string.Join("; ", world.Graph.Offences.Distinct()));
    }

    static async Task UnknownAsync(Suite suite, (int Status, string Code, string Words) no)
    {
        string when = $" ({no.Status})";
        await using var world = new World(); world.Graph.NoRecall = no; var key = world.Key(Sent(world)); var other = world.Key(Sent(world, "Another"));
        var problem = await world.Fails(() => world.Provider.RecallAsync(key, false, None));
        suite.Check(problem is { Error: MailError.NotSupported } && problem.Message.Contains("Your message wasn't changed") && !problem.Message.Contains("moved or deleted"), "A mailbox that doesn't know the request says nothing against the message" + when, problem?.Message);
        suite.Check((await world.Run(world.Provider.RecallPageAsync(key, None)))?.AbsoluteUri.StartsWith("https://outlook.office365.com/") == true, "The message can be opened in Outlook on the web instead" + when);
        suite.Check(await world.Fails(() => world.Provider.RecallObstacleAsync(other, None)) is { Error: MailError.NotSupported } && world.Graph.Count("POST", ".+/recall") == 1, "That is remembered, so the next message isn't tried in vain" + when);
        suite.Check(await world.Run(world.Provider.RecallStatusAsync(key, None)) == null, "Nothing claims that a recall is under way" + when);
        world.Graph.NoRecall = null; await world.RestartAsync();
        suite.Check(await world.Run(world.Provider.RecallAsync(key, false, None)) is { ByMail: true }, "After a restart it is tried again" + when);
    }

    static async Task RefusedAsync(Suite suite)
    {
        await using var world = new World(); var sent = Sent(world); var key = world.Key(sent);
        world.Graph.NoRecall = (403, "ErrorAccessDenied", "Recall is off."); suite.Check(await world.Fails(() => world.Provider.RecallAsync(key, false, None)) is { Error: MailError.AccessDenied }, "An organisation that forbids it is reported as that");
        world.Graph.NoRecall = null; suite.Check(await world.Run(world.Provider.RecallObstacleAsync(key, None)) == null, "Such a refusal isn't taken for a missing request");
        foreach (var loss in new[] { Loss.Before, Loss.After })
        {
            world.Graph.Trouble = a => a.Path.EndsWith("/recall") ? new(loss) : null; int before = world.Graph.Count("POST", ".+/recall"); var problem = await world.Fails(() => world.Provider.RecallAsync(key, false, None));
            suite.Check(problem?.Message.Contains("isn't certain") == true && world.Graph.Count("POST", ".+/recall") == before + 1, $"A lost answer ({loss}) is told as uncertain, and nothing is sent twice", problem?.Message);
        }
        foreach (var (link, fine) in new (string? Link, bool Fine)[] { ("https://outlook.office.com/mail/id/1", true), ("http://outlook.office.com/mail/id/1", false), ("https://outlook.office.com.cove.example/mail", false), ("https://user@outlook.office.com/mail", false), ("https://outlook.office.com:444/mail", false), ("mail/id/1", false), (null, false) })
        {
            sent.Fields["webLink"] = link; suite.Check(await world.Run(world.Provider.RecallPageAsync(key, None)) != null == fine, $"{(fine ? "Opened" : "Not opened")} from Correspo: {link ?? "no address"}");
        }
    }

    static async Task PersonalAsync(Suite suite)
    {
        await using var world = new World(); var sent = Sent(world, link: "https://outlook.live.com/owa/?ItemID=practice");
        suite.Check(await world.Run(world.Provider.RecallObstacleAsync(world.Key(sent), None)) is { } why && why.Contains("only for work and school accounts"), "A personal account with an address of its own is noticed by where its mail is shown");
        foreach (var address in new[] { "mira@outlook.com", "mira@Hotmail.com" })
        {
            await using var own = new GraphProvider(new("p", "Mira", new("Mira Haddad", address), []), world.SignIn, world.Clock, world.Graph, TimeSpan.FromDays(30));
            suite.Check(!own.Info.Can(Capability.Recall) && own.Info.Can(Capability.Send), $"Personal accounts have no recall: {address}");
        }
    }
}
