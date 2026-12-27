using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

public sealed class StoreListChecks : IChecks
{
    public string Area => "Store lists";
    public int Minimum => 41;

    public async Task RunAsync(Suite suite)
    {
        await Scopes(suite);
        await Copies(suite);
        await Mailboxes(suite);
        await LocalDrafts(suite);
    }

    /// <summary>One email in the user's own mailbox and in one that colleagues share.</summary>
    static async Task Mailboxes(Suite suite)
    {
        await using var w = new StoreWorld(suite, "mailboxes");
        w.AddAccount("b", Lina); w.AddAccount("team", Hadi, shared: true);
        // The shared mailbox is listed first and holds the newer copy, so neither order nor date can be what decides.
        w.Provider.People.Reverse();
        var at = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero); static MessageHeader Unread(MessageHeader h) => h with { Unread = true };
        var own = w.Mail("Both", Nora, [Me, Hadi], id: "own", mid: "<both@mail.example>", date: at, with: Unread);
        w.Mail("Both", Nora, [Me, Hadi], id: "shared", mid: "<both@mail.example>", date: at.AddSeconds(9), account: "team", with: Unread);
        w.Mail("To the team", Me, [Hadi], id: "sent", mid: "<team@mail.example>", date: at.AddHours(-1));
        w.Mail("To the team", Me, [Hadi], id: "got", mid: "<team@mail.example>", date: at.AddHours(-1), account: "team", with: Unread);
        w.Mail("Between my own", Me, [Lina], id: "went", mid: "<own@mail.example>", date: at.AddHours(-2));
        w.Mail("Between my own", Me, [Lina], id: "came", mid: "<own@mail.example>", date: at.AddHours(-2), account: "b");
        await w.OpenAsync(suite);
        async Task<string> Rows(ListScope scope) => string.Join(' ', (await w.Box.ListAsync(scope, BoxFilter.All, None)).Rows.Select(r => $"{r.Key.Id}({string.Join(' ', (r.Copies ?? []).Select(k => k.Id))})"));
        async Task Now(MessageHeader h) { w.Provider.Put(h); await w.Box.SyncAsync(None); }
        async Task<int> Count(string name) => (await w.Subjects()).Single(f => f.Name == name).Unread;
        suite.Equal("own(shared) sent(got) came(went)", await Rows(ListScope.Latest), "my own copy stands for a shared one, and between my own accounts the received one stands for the sent one");
        suite.Equal("own(shared) got()", await Rows(new(ScopeKind.Unread)), "mail I sent to a shared mailbox is still unread there");
        await Now(own with { Unread = false });
        suite.Equal("got()", await Rows(new(ScopeKind.Unread)), "an email I have read isn't unread again because colleagues haven't read theirs");
        suite.Equal(0, await Count("Both"), "nor does its subject say so");
        suite.Equal(1, await Count("To the team"), "a subject still counts what is unread");
        suite.Equal("shared got", string.Join(' ', (await w.Box.ListAsync(ListScope.Folder("team", "inbox"), BoxFilter.All, None)).Rows.Where(r => r.Header.Unread).Select(r => r.Key.Id)), "the shared folder shows its own state");
        await Now(own with { Unread = false, FolderId = "archive" });
        suite.Equal("sent(got) came(went)", await Rows(ListScope.Latest), "archiving my copy takes the email out of the latest mail");
        await Now(own with { Unread = false, FolderId = "junk" });
        suite.Equal("shared() sent(got) came(went)", await Rows(ListScope.Latest), "a copy in Junk hides nothing");
        suite.Equal("shared() got()", await Rows(new(ScopeKind.Unread)), "and the other copy counts as unread again");
        suite.Equal(1, await Count("Both"), "in its subject too");
    }

    static async Task Scopes(Suite suite)
    {
        await using var w = new StoreWorld(suite, "scopes");
        var noon = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
        w.Mail("Plan", Nora, id: "tieA", date: noon);
        w.Mail("Plan", Nora, id: "tieB", date: noon);
        w.Mail("Plan", Nora, id: "offset", date: new(2026, 3, 10, 14, 30, 0, TimeSpan.FromHours(4)));
        w.Mail("Plan", Me, [Nora], id: "sent", date: noon.AddHours(1));
        w.Mail("Plan", Nora, id: "unread", date: noon.AddHours(2), with: h => h with { Unread = true });
        w.Mail("Plan", Nora, id: "flagged", folder: "archive", date: noon.AddHours(3), with: h => h with { Unread = true, Flag = new(FlagState.Flagged) });
        w.Mail("Plan", Nora, id: "done", date: noon.AddHours(4), with: h => h with { Flag = new(FlagState.Complete) });
        w.Mail("Plan", Me, [Nora], id: "draft", folder: "drafts", date: noon.AddHours(5), with: h => h with { Draft = true, Outgoing = false });
        w.Mail("Plan", Nora, id: "deleted", folder: "deleted", date: noon.AddHours(6), with: h => h with { Unread = true });
        w.Mail("Plan", Nora, id: "junk", folder: "junk", date: noon.AddHours(7));
        w.Mail("Plan", Me, [Nora], id: "waiting", folder: "outbox", date: noon.AddHours(8));
        await w.OpenAsync(suite);

        async Task Is(string expected, ListScope scope, string id, BoxFilter filter = BoxFilter.All) => suite.Equal(expected, string.Join(' ', await w.Ids(scope, filter)), id);
        await Is("done unread sent tieB tieA offset", ListScope.Latest, "latest is newest first, across time zones, without drafts, junk, deleted, outbox or archived mail");
        await Is("done unread sent tieB tieA offset", ListScope.Latest, "equal times keep their order when asked again");
        await Is("flagged", ListScope.Folder("a", "archive"), "archived mail is in its own folder");
        await Is("flagged unread", new(ScopeKind.Unread), "unread leaves out deleted mail, but never hides archived mail");
        await Is("sent", new(ScopeKind.Sent), "sent lists what this account sent");
        await Is("flagged", new(ScopeKind.Flagged), "flagged leaves out completed flags");
        await Is("draft", new(ScopeKind.Drafts), "drafts lists the service's drafts");
        await Is("deleted", ListScope.Folder("a", "deleted"), "an ordinary folder shows its own contents");
        await Is("done unread tieB tieA offset", ListScope.Latest, "Inbox means received, wherever it's filed", BoxFilter.Inbox);
        await Is("sent", ListScope.Latest, "Sent narrows the current list", BoxFilter.Sent);
        await Is("", new(ScopeKind.Unread), "a filter can leave nothing", BoxFilter.Sent);
        string id = (await w.Box.ListAsync(ListScope.Latest, BoxFilter.All, None)).Rows[0].SubjectId;
        await Is("draft done flagged unread sent tieB tieA offset", ListScope.Subject(id), "a subject shows the whole correspondence and its draft");
        await Is("sent", ListScope.Subject(id), "Sent works inside a subject", BoxFilter.Sent);
        suite.Equal("7 True", (await w.Subjects()).Select(f => $"{f.Count} {f.HasDraft}").Single(), "the subject counts messages, not drafts, and shows the draft cue");
        var missing = await w.Box.ListAsync(ListScope.Subject("gone"), BoxFilter.All, None);
        suite.Check(missing.Rows.Count == 0 && missing.Notice == "This subject no longer exists.", "a list for a missing subject says so", missing.Notice);
        var titles = new[] { ListScope.Latest, ListScope.Folder("a", "sent"), ListScope.Subject(id), ListScope.Search("plan", ListScope.Subject(id)) }.Select(s => w.Box.ListAsync(s, BoxFilter.All, None).Result.Title);
        suite.Equal("Latest mail|Sent Items|Plan|Results in Plan", string.Join('|', titles), "every list has a title that states its scope");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        bool stopped = false;
        try { await w.Box.ListAsync(ListScope.Latest, BoxFilter.All, cancelled.Token); } catch (OperationCanceledException) { stopped = true; }
        suite.Check(stopped, "a cancelled list never returns rows");
    }

    static async Task Copies(Suite suite)
    {
        await using var w = new StoreWorld(suite, "copies");
        var at = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
        w.Mail("Self", Me, [Me], id: "mine", mid: "<one@mail.example>", date: at.AddSeconds(5));
        w.Mail("Self", Me, [Me], id: "came", mid: "<one@mail.example>", date: at, folder: "inbox", with: h => h with { Outgoing = false });
        w.Mail("Self", Me, [Me], id: "filed", mid: "<one@mail.example>", date: at, folder: "inbox", with: h => h with { Outgoing = false });
        w.Mail("No id", Nora, id: "bare1", mid: "", folder: "sent", date: at.AddHours(-1));
        w.Mail("No id", Nora, id: "bare2", mid: "", folder: "sent", date: at.AddHours(-1));
        await w.OpenAsync(suite);
        var rows = (await w.Box.ListAsync(ListScope.Latest, BoxFilter.All, None)).Rows;
        suite.Equal("filed(mine came) bare2() bare1()", string.Join(' ', rows.Select(r => $"{r.Key.Id}({string.Join(' ', (r.Copies ?? []).Select(k => k.Id))})")), "copies collapse onto the received one, and messages without an id never do");
        suite.Equal("mine", string.Join(' ', await w.Ids(ListScope.Latest, BoxFilter.Sent)), "copies collapse after filtering, so Sent still finds the sent one");
        suite.Equal("filed came", string.Join(' ', await w.Ids(ListScope.Folder("a", "inbox"))), "a folder shows every item it holds");
        suite.Equal("filed came", string.Join(' ', await w.Ids(ListScope.Search("self", ListScope.Folder("a", "inbox")))), "a search inside a folder shows every item too");
        suite.Equal("1 of 2", $"{(await w.Subjects()).Single(f => f.Name == "Self").Count} of {(await w.Subjects()).Count}", "the subject counts the copies once");
    }

    static async Task LocalDrafts(Suite suite)
    {
        await using var w = new StoreWorld(suite, "drafts");
        var source = w.Mail("Arabic proof", Nora);
        await w.OpenAsync(suite);
        string subject = await w.SubjectOf(source);
        var draft = await w.Drafts.SaveAsync(new Draft
        {
            Id = Guid.NewGuid(), Account = "a", From = Me, To = [Nora], Mode = ComposeMode.Reply, Source = source.Key, InReplyTo = source.InternetMessageId, Subject = "A different title",
            Html = "<p>Working on the cobalt table</p>", Updated = new(2026, 3, 18, 8, 0, 0, TimeSpan.Zero),
            Attachments = [new("f1", "Cover v2.pdf", "application/pdf", 10, "stored bytes"), new("i1", "logo.png", "image/png", 5, "x", true)],
        }, None);
        var key = MessageKey.ForDraft("a", draft.Id);
        var row = (await w.Box.ListAsync(ListScope.Subject(subject), BoxFilter.All, None)).Rows[0];
        suite.Check(row.Key == key && row.SubjectId == subject && row.Header is { Draft: true, Preview: "Working on the cobalt table", AttachmentNames: ["Cover v2.pdf"] }, "a saved draft shows at once in the subject it answers", row.Header.ToString());
        suite.Check((await w.Subjects()).Single() is { HasDraft: true, Count: 1 }, "the subject shows a draft cue without counting it");
        suite.Equal(key.Id, string.Join(' ', await w.Ids(new(ScopeKind.Drafts))), "drafts lists drafts from this computer");
        suite.Equal("m1", string.Join(' ', await w.Ids(ListScope.Latest)), "drafts stay out of the latest mail");
        suite.Equal(key.Id, await w.Find("cobalt from:sara attachment:cover -attachment:logo"), "a draft can be found by its text and files");
        suite.Equal("", await w.Find("cobalt isread:no"), "a draft is never unread");
        suite.Equal("stored bytes", System.Text.Encoding.UTF8.GetString(await w.Box.AttachmentAsync(key, "f1", None)), "a draft's attachment comes from the draft store");
        w.Provider.Remove(source.Key);
        w.Provider.Put(source with { Key = new("a", "moved"), FolderId = "archive" });
        w.Provider.Bodies[new("a", "moved")] = "";
        await w.Box.SyncAsync(None);
        suite.Equal(subject, await w.Box.SubjectOfAsync(key, None), "a draft still belongs to its subject after the source has moved");
        await suite.Until(() => w.Changes.Any(c => c.Aspects.HasFlag(MailboxAspect.Drafts) && c.Added.Contains(key)), "the draft event");
        await w.Drafts.DiscardAsync(draft.Id, None);
        suite.Check((await w.Ids(new(ScopeKind.Drafts))).Length == 0 && !(await w.Subjects()).Single().HasDraft, "a discarded draft disappears with its cue");
    }
}
