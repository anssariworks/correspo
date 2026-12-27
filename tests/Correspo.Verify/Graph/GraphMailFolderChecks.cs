using System.Text.Json.Nodes;
using static Correspo.Verify.GraphMail.World;

namespace Correspo.Verify.GraphMail;

public sealed class GraphMailFolderChecks : IChecks
{
    public string Area => "Graph mail · folders";
    public int Minimum => 28;

    public async Task RunAsync(Suite suite)
    {
        await TreeAsync(suite);
        await EditAsync(suite);
        await DeleteAsync(suite);
        await LostAsync(suite);
    }

    static async Task<IReadOnlyList<MailFolder>> TreeOf(World world) => await world.Run(world.Provider.FoldersAsync("m365", None));

    static async Task TreeAsync(Suite suite)
    {
        await using var world = new World();
        var project = world.Graph.Add("Harbour");
        var inner = world.Graph.Add("Drawings", project.Id);
        var under = world.Graph.Add("Under the Inbox", "inbox");
        world.Mail("One", inner.Id); world.Mail("Two", inner.Id, with: i => i.Fields["isRead"] = true);
        var tree = await TreeOf(world);
        FolderKind Kind(string id) => tree.Single(f => f.Id == id).Kind;
        suite.Check(Kind("inbox") == FolderKind.Inbox && Kind("sentitems") == FolderKind.Sent && Kind("drafts") == FolderKind.Drafts && Kind("deleteditems") == FolderKind.Deleted && Kind("junkemail") == FolderKind.Junk && Kind("archive") == FolderKind.Archive && Kind("outbox") == FolderKind.Outbox
            && Kind(project.Id) == FolderKind.Other, "Standard folders are recognised in a mailbox in another language");
        suite.Check(tree.Single(f => f.Id == inner.Id) is { ParentId: var parent, Name: "Drawings", Total: 2, Unread: 1, Account: "m365" } && parent == project.Id, "Subfolders have their parent, name and counts");
        suite.Check(tree.Single(f => f.Id == under.Id).ParentId == "inbox" && tree.Single(f => f.Id == "inbox") is { ParentId: null, Name: "Posteingang" }, "A top folder has no parent, and names stay as they are");
        suite.Check(tree.All(f => f.Name != "Unread mail") && tree.Count == 10, "Search folders are left out");
        suite.Check(tree[0].Kind == FolderKind.Inbox, "The Inbox is the first of them");
        world.Graph.Requests.Clear();
        await TreeOf(world);
        suite.Check(!world.Graph.Requests.Any(r => r.Path == "me/mailFolders/junkemail"), "What the standard folders are is asked only once");
        suite.Check(await world.Fails(() => world.Provider.FoldersAsync("somebody", None)) is { Error: MailError.NotFound }, "Another account's folders aren't answered from this mailbox");
        suite.Check(world.Provider.Info is { Id: "microsoft", Name: "Microsoft 365", Live: true, Limitation.Length: > 40 } info && info.Can(Capability.Read | Capability.ChangeState | Capability.Move | Capability.Delete | Capability.Send | Capability.ManageFolders | Capability.Calendar | Capability.Directory | Capability.Rules | Capability.AutomaticReplies | Capability.Recall | Capability.SendLater), "The provider says what it is and what it can do");
        suite.Check((await world.Provider.AccountsAsync(None)).Single() == Owner, "It has the account it was given");
    }

    static async Task EditAsync(Suite suite)
    {
        await using var world = new World();
        Task<MailFolder> Create(string? parent, string name) => world.Run(world.Provider.CreateFolderAsync("m365", parent, name, None));
        var top = await Create(null, "  Harbour ");
        var child = await Create(top.Id, "Drawings");
        suite.Check(top is { Name: "Harbour", ParentId: null, Kind: FolderKind.Other } && child.ParentId == top.Id && (await TreeOf(world)).Any(f => f.Id == child.Id && f.ParentId == top.Id), "Folders are made at the top and inside others");
        suite.Check(await world.Fails(() => Create(null, "harbour")) is { Error: MailError.Conflict, Message: "There's already a folder with that name here." }, "A name that is taken is refused");
        suite.Check(await world.Fails(() => Create(null, "  ")) is { Error: MailError.Invalid } && await world.Fails(() => Create(null, new string('x', 256))) is { Error: MailError.Invalid }, "A folder needs a name of a sensible length");
        suite.Check(await world.Fails(() => Create("nowhere", "Lost")) is { Error: MailError.NotFound, Message: "The parent folder no longer exists." }, "A parent that is gone is named as the reason");
        var renamed = await world.Run(world.Provider.RenameFolderAsync("m365", child.Id, "Plans", None));
        suite.Check(renamed is { Name: "Plans" } && renamed.Id == child.Id && renamed.ParentId == top.Id && world.Graph.Places.Any(p => p.Id == child.Id && p.Name == "Plans"), "A folder is renamed and keeps its id");
        await Create(top.Id, "Other");
        suite.Check(await world.Fails(() => world.Provider.RenameFolderAsync("m365", child.Id, "Other", None)) is { Error: MailError.Conflict }, "It can't take a name that is taken");
        suite.Check(await world.Fails(() => world.Provider.RenameFolderAsync("m365", "inbox", "Mine", None)) is { Error: MailError.Invalid } && await world.Fails(() => world.Provider.DeleteFolderAsync("m365", "archive", None)) is { Error: MailError.Invalid } && world.Graph.Places.Any(p => p.Name == "Posteingang"), "Folders every mailbox has can't be renamed or deleted");
        suite.Check(await world.Fails(() => world.Provider.RenameFolderAsync("m365", "nowhere", "Mine", None)) is { Error: MailError.NotFound }, "A folder that is gone is said to be gone");
    }

    static JsonObject Rule(string folder) => new() { ["displayName"] = "File it", ["isEnabled"] = true, ["actions"] = new JsonObject { ["moveToFolder"] = folder } };

    static async Task DeleteAsync(Suite suite)
    {
        await using var world = new World();
        var project = world.Graph.Add("Harbour");
        var inner = world.Graph.Add("Drawings", project.Id);
        var kept = world.Graph.Add("Kept");
        var items = Enumerable.Range(0, 130).Select(i => world.Mail("Mail " + i, i % 2 == 0 ? project.Id : inner.Id)).ToArray();
        var other = world.Mail("Other", kept.Id);
        (world.Graph.Rules["r1"], world.Graph.Rules["r2"]) = (Rule(inner.Id), Rule(kept.Id));
        await world.SyncAsync();
        await world.Run(world.Provider.DeleteFolderAsync("m365", project.Id, None));
        suite.Check(!world.Graph.Places.Any(p => p.Id == project.Id || p.Id == inner.Id) && world.Graph.Places.Any(p => p == kept), "The folder goes with its subfolders");
        suite.Check(items.All(i => i.Folder == "deleteditems") && world.Graph.In("deleteditems").Length == 130 && other.Folder == kept.Id, "Every message in them is in Deleted Items");
        suite.Check(!(bool)world.Graph.Rules["r1"]["isEnabled"]! && (bool)world.Graph.Rules["r2"]["isEnabled"]!, "A rule that files mail there is switched off, and others stay on");
        await world.SyncAsync();
        suite.Check(world.Wrong() == null && world.Removals.Count == 0, "The sync agrees and removes nothing", world.Wrong());

        var secret = world.Graph.Add("Rules are not mine");
        world.Mail("In it", secret.Id);
        world.Graph.Trouble = a => a.Path.Contains("messageRules") ? new(Status: 403) : null;
        await world.Run(world.Provider.DeleteFolderAsync("m365", secret.Id, None));
        suite.Check(!world.Graph.Places.Contains(secret), "Without the right to change rules a folder can still be deleted");

        var stuck = world.Graph.Add("Stuck");
        var held = world.Mail("Held", stuck.Id);
        world.Graph.Trouble = a => a.Path.EndsWith("/move") ? new(Status: 403) : null;
        suite.Check(await world.Fails(() => world.Provider.DeleteFolderAsync("m365", stuck.Id, None)) is { Error: MailError.AccessDenied } && world.Graph.Places.Contains(stuck) && held.Folder == stuck.Id, "While a message can't be moved out, the folder stays");
    }

    static async Task LostAsync(Suite suite)
    {
        List<string> wrong = [];
        foreach (var loss in new[] { Loss.Unsent, Loss.Before, Loss.After })
            for (int at = 1; at < 16; at++)
            {
                await using var world = new World();
                var project = world.Graph.Add("Harbour");
                var items = Enumerable.Range(0, 3).Select(i => world.Mail("Mail " + i, project.Id)).ToArray();
                int seen = 0;
                world.Graph.Trouble = a => !a.Inner && ++seen == at ? new(loss) : null;
                var problem = await world.Fails(() => world.Provider.DeleteFolderAsync("m365", project.Id, None));
                if (world.Graph.Items.Count != 3 || items.Any(i => i.Folder != "deleteditems" && i.Folder != project.Id)) wrong.Add($"{loss} at {at}: messages were lost");
                if (problem == null && world.Graph.Places.Contains(project)) wrong.Add($"{loss} at {at}: it said yes, but the folder is there");
                if (seen < at) break;
            }
        suite.Check(wrong.Count == 0, "Deleting a folder never loses a message, whichever answer is lost", string.Join(" | ", wrong.Take(4)));

        foreach (var loss in new[] { Loss.Before, Loss.After })
        {
            await using var world = new World();
            world.Graph.Trouble = a => a.Is("POST", "me/mailFolders") ? new(loss) : null;
            MailFolder? made = null;
            var problem = await world.Fails(async () => made = await world.Provider.CreateFolderAsync("m365", null, "Harbour", None));
            suite.Check(loss == Loss.After ? made?.Id == world.Graph.Places.Single(p => p.Name == "Harbour").Id : problem is { Error: MailError.Offline } && world.Graph.Places.All(p => p.Name != "Harbour"), $"Making a folder, answer lost {(loss == Loss.After ? "after" : "before")} the work: the outcome is what happened");
            world.Graph.Trouble = _ => null;
            var place = world.Graph.Add("Old name");
            int once = 0;
            world.Graph.Trouble = a => a.Method == "PATCH" && once++ == 0 ? new(loss) : null;
            suite.Check((await world.Run(world.Provider.RenameFolderAsync("m365", place.Id, "New name", None))).Name == "New name" && place.Name == "New name", $"Renaming, answer lost {(loss == Loss.After ? "after" : "before")} the work: the second try settles it");
        }
    }
}
