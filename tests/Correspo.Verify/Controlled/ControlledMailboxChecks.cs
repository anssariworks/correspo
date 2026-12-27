using Correspo.Controlled;
using MimeKit;
using static Correspo.Verify.ControlledLab;

namespace Correspo.Verify;

/// <summary>Synchronisation, changes, rules, automatic replies, recall and people.</summary>
sealed class ControlledMailboxChecks : IChecks
{
    public string Area => "Controlled mailbox";
    public int Minimum => 142;

    public async Task RunAsync(Suite s)
    {
        await Syncing(s);
        await Changes(s);
        await Conflicts(s);
        await RulesAtWork(s);
        await Replies(s);
        await Recall(s);
        await Directory(s);
    }

    static async Task<List<SyncPage>> Pull(IMailProvider client, string account, string? cursor)
    {
        List<SyncPage> pages = [];
        await foreach (var page in client.SyncAsync(account, cursor, default)) pages.Add(page);
        return pages;
    }

    static async Task Syncing(Suite s)
    {
        await using var lab = await OpenAsync(s, "sync");
        await lab.Service.WriteAsync(w =>
        {
            for (int i = 0; i < 600; i++) { w.Now = Start.AddMinutes(i - 600); Delivery.Submit(w, lab.Mail(Eve, Ann, "Item " + i)); }
            return 0;
        }, null, default);
        var pages = await Pull(lab.As(Ann), Ann, null);
        s.Equal("250 250 100", string.Join(' ', pages.Select(p => p.Upserts.Count)), "a first download comes in bounded pages");
        s.Equal("True True False", string.Join(' ', pages.Select(p => p.More)), "only the last page says there's no more");
        s.Equal(string.Join(',', Enumerable.Range(0, 600).Reverse().Select(i => "Item " + i)), string.Join(',', pages.SelectMany(p => p.Upserts).Select(h => h.Subject)), "a first download is newest first, complete and without repeats");
        s.Equal("250/600 500/600 600/600", string.Join(' ', pages.Select(p => $"{p.Done}/{p.Total}")), "progress is reported");
        s.Check(pages.All(p => !p.Reset), "a first download isn't a reset");
        var resumed = await Pull(lab.As(Ann), Ann, pages[0].Cursor);
        s.Equal("Item 349", resumed[0].Upserts[0].Subject, "an interrupted download resumes where it stopped");
        var idle = await Pull(lab.As(Ann), Ann, pages[^1].Cursor);
        s.Check(idle is [{ Upserts.Count: 0, Removed.Count: 0, More: false }], "with nothing new there's one empty page");

        var inbox = lab.In(Ann);
        var archive = await lab.Folder(Ann, FolderKind.Archive);
        await lab.As(Ann).ApplyAsync(new MailChange.Move([inbox[0].Key], archive), default);
        await lab.As(Ann).ApplyAsync(new MailChange.Purge([inbox[1].Key]), default);
        await lab.Sent(lab.Mail(Eve, Ann, "Fresh"));
        var delta = (await Pull(lab.As(Ann), Ann, idle[0].Cursor)).Single();
        s.Equal("Item 0,Fresh", string.Join(',', delta.Upserts.Select(h => h.Subject)), "an incremental round brings only what changed");
        s.Check(delta.Upserts[0].Key == inbox[0].Key && delta.Upserts[0].FolderId == archive && !delta.Removed.Contains(inbox[0].Key.Id), "a move inside a mailbox keeps the id and reports the new folder");
        s.Equal(inbox[1].Key.Id, delta.Removed.Single(), "a purge is reported as removed");

        // New mail and a deletion while the first download is under way.
        List<string> seen = [], removed = [];
        int page = 0;
        await foreach (var part in lab.As(Ann).SyncAsync(Ann, null, default))
        {
            seen.AddRange(part.Upserts.Select(h => h.Subject));
            removed.AddRange(part.Removed);
            if (++page == 1) { await lab.Sent(lab.Mail(Eve, Ann, "During")); await lab.As(Ann).ApplyAsync(new MailChange.Purge([inbox[300].Key]), default); }
        }
        s.Check(seen.Contains("During") && removed.Contains(inbox[300].Key.Id), "changes made during a first download aren't missed");

        var old = delta.Cursor;
        await lab.As(Ann).ApplyAsync(new MailChange.Purge([inbox[2].Key]), default);
        await lab.Pass(TimeSpan.FromDays(29));
        s.Equal(false, (await Pull(lab.As(Ann), Ann, old))[0].Reset, "a cursor within the retention time still works");
        await lab.Pass(TimeSpan.FromDays(2));
        var reset = await Pull(lab.As(Ann), Ann, old);
        s.Check(reset[0].Reset && !reset[1].Reset && reset.Sum(p => p.Upserts.Count) == lab.Service.Inspect(Ann).Count, "a cursor that's too old starts again and brings everything");
        s.Check((await Pull(lab.As(Ann), Ann, "nonsense"))[0].Reset && (await Pull(lab.As(Ann), Ann, "00000000.d.5"))[0].Reset && (await Pull(lab.As(Ann), Ann, old[..8] + ".d.99999999"))[0].Reset, "a cursor from elsewhere starts again");
        var fresh = reset[^1].Cursor;
        lab.Restart();
        s.Check(await Pull(lab.As(Ann), Ann, fresh) is [{ Reset: false, Upserts.Count: 0 }], "a cursor stays valid across a restart");

        await using var both = lab.Service.Connect(Ann, Desk);
        var target = (await both.FoldersAsync(Desk, default)).First(f => f.Kind == FolderKind.Inbox).Id;
        var moved = (await both.ApplyAsync(new MailChange.Move([inbox[5].Key], target), default)).Single();
        s.Check(moved is { Ok: true, NewKey.Account: Desk } && lab.In(Desk).Single().Key == moved.NewKey && lab.In(Desk).Single().Mime.AsSpan().SequenceEqual(inbox[5].Mime), "a move to another mailbox gives a new key and the same bytes");
        s.Equal(inbox[5].Key.Id, (await Pull(both, Ann, fresh)).Single().Removed.Single(), "the mailbox it left reports it as removed");
        s.Equal(moved.NewKey, (await Pull(both, Desk, null))[0].Upserts.Single().Key, "the mailbox it reached reports it as added");
    }

    static async Task Changes(Suite s)
    {
        await using var lab = await OpenAsync(s, "changes");
        for (int i = 0; i < 4; i++) await lab.Sent(lab.Mail(Eve, Ann, "Mail " + i));
        var client = lab.As(Ann);
        var keys = lab.In(Ann).Select(i => i.Key).ToArray();
        List<string> told = [];
        client.Changed += a => { lock (told) told.Add(a); };

        var due = new DateTimeOffset(2026, 6, 5, 17, 0, 0, TimeSpan.FromHours(4));
        await client.ApplyAsync(new MailChange.SetFlag([keys[0]], new(FlagState.Flagged, due, Start.AddDays(1))), default);
        await client.ApplyAsync(new MailChange.SetCategories([keys[0]], ["Approved", " approved ", "مهم", ""]), default);
        await client.ApplyAsync(new MailChange.SetUnread([keys[0], keys[1]], false), default);
        lab.Restart();
        client = lab.As(Ann);
        var headers = (await lab.Headers(Ann)).ToDictionary(h => h.Key);
        s.Equal(new FollowUp(FlagState.Flagged, due, Start.AddDays(1)), headers[keys[0]].Flag, "a flag keeps its due date, offset and reminder across a restart");
        s.Equal("Approved,مهم", string.Join(',', headers[keys[0]].Categories), "categories are stored tidily");
        s.Check(!lab.In(Ann)[0].Unread && !lab.In(Ann)[1].Unread && lab.In(Ann)[2].Unread, "read state changes only on the chosen items");
        s.Check(told.Count == 3 && told.All(a => a == Ann), "each change is announced for its account");
        await client.ApplyAsync(new MailChange.SetUnread([keys[0]], false), default);
        s.Equal(headers[keys[0]].Stamp, (await lab.Headers(Ann)).Single(h => h.Key == keys[0]).Stamp, "a change that changes nothing leaves the stamp alone");

        var deleted = await lab.Folder(Ann, FolderKind.Deleted);
        var mixed = await client.ApplyAsync(new MailChange.Move([keys[1], new(Ann, "m-none"), new(Bob, keys[2].Id), default, keys[2]], deleted), default);
        s.Equal("True False False False True", string.Join(' ', mixed.Select(r => r.Ok)), "a change to several items can partly fail");
        s.Equal("NotFound AccessDenied AccessDenied", string.Join(' ', mixed.Where(r => !r.Ok).Select(r => r.Error)), "each failure has its own reason");
        s.Equal(2, lab.In(Ann, FolderKind.Deleted).Count, "the items that could move did");
        s.Equal(MailError.NotFound, (await client.ApplyAsync(new MailChange.Move([keys[1]], "f-none"), default)).Single().Error, "a move to a missing folder fails and says so");
        s.Equal(MailError.Invalid, (await client.ApplyAsync(new MailChange.Move([keys[1]], (await lab.Folder(Ann, FolderKind.Outbox))), default)).Single().Error, "mail can't be moved into the Outbox");
        s.Equal(MailError.AccessDenied, (await client.ApplyAsync(new MailChange.Copy([keys[1]], await lab.Folder(Bob, FolderKind.Inbox)), default)).Single().Error, "mail can't be copied into somebody else's mailbox");
        lab.Faults.FailChange(keys[0].Id, MailError.Timeout);
        s.Equal("Timeout ", string.Join(' ', (await client.ApplyAsync(new MailChange.SetUnread([keys[0], keys[3]], true), default)).Select(r => r.Error)), "one item can be made to fail");
        lab.Faults.Clear();
        await client.ApplyAsync(new MailChange.Copy([keys[0]], deleted), default);
        var copy = lab.In(Ann, FolderKind.Deleted).Single(i => Open(i).Subject == "Mail 0");
        s.Check(copy.Key != keys[0] && copy.Mime.AsSpan().SequenceEqual(lab.In(Ann)[0].Mime) && (await lab.Header(copy)).Categories.Count == 2, "a copy has its own key, the same bytes and the same categories");
        var twice = await client.ApplyAsync(new MailChange.Purge([keys[3], keys[3]]), default);
        s.Equal("True False", string.Join(' ', twice.Select(r => r.Ok)), "purging the same item twice in one call is reported honestly");
        s.Equal(MailError.NotFound, await Error(() => client.ContentAsync(keys[3], default)), "purged mail can't be opened");
        lab.Faults.ReadOnly = true;
        s.Equal(MailError.ReadOnly, await Error(() => client.ApplyAsync(new MailChange.Purge([keys[0]]), default)), "read-only refuses every change");
        lab.Faults.Clear();

        var made = await client.CreateFolderAsync(Ann, null, "  عملاء ", default);
        var child = await client.CreateFolderAsync(Ann, made.Id, "Cove", default);
        s.Check(made.Name == "عملاء" && child.ParentId == made.Id, "folders can be made and nested");
        s.Equal(MailError.Conflict, await Error(() => client.CreateFolderAsync(Ann, made.Id, "COVE", default)), "a second folder with the same name is refused");
        s.Equal("Invalid Invalid NotFound", $"{await Error(() => client.CreateFolderAsync(Ann, null, " ", default))} {await Error(() => client.CreateFolderAsync(Ann, null, new string('x', 256), default))} {await Error(() => client.CreateFolderAsync(Ann, "f-none", "x", default))}", "unusable folder names and parents are refused");
        await client.ApplyAsync(new MailChange.Move([keys[0]], child.Id), default);
        s.Check((await client.FoldersAsync(Ann, default)).Single(f => f.Id == child.Id) is { Total: 1, Unread: 0 }, "folders count their items");

        var renamed = await client.RenameFolderAsync(Ann, made.Id, " Clients ", default);
        s.Check(renamed is { Name: "Clients", Total: 0 } && renamed.Id == made.Id && (await client.FoldersAsync(Ann, default)).Single(f => f.Id == child.Id).ParentId == made.Id, "renaming keeps the folder, its id and its subfolders");
        s.Equal("CLIENTS", (await client.RenameFolderAsync(Ann, made.Id, "CLIENTS", default)).Name, "a folder can change the case of its own name");
        var other = await client.CreateFolderAsync(Ann, null, "Other", default);
        s.Equal("Conflict Invalid NotFound", $"{await Error(() => client.RenameFolderAsync(Ann, other.Id, "clients", default))} {await Error(() => client.RenameFolderAsync(Ann, other.Id, " ", default))} {await Error(() => client.RenameFolderAsync(Ann, "f-none", "x", default))}", "a taken, empty or unknown name is refused");
        string inboxId = await lab.Folder(Ann, FolderKind.Inbox);
        s.Equal("Invalid Invalid", $"{await Error(() => client.RenameFolderAsync(Ann, inboxId, "Post", default))} {await Error(() => client.DeleteFolderAsync(Ann, inboxId, default))}", "the mailbox's own folders can't be renamed or deleted");
        var rules = (IMailRules)client; var bound = await rules.SaveRuleAsync(Ann, new("", "To Cove", true, 1, new(From: "nobody"), null, new(MoveTo: child.Id)), default); var free = await rules.SaveRuleAsync(Ann, new("", "To Other", true, 2, new(From: "nobody"), null, new(MoveTo: other.Id)), default);
        var place = (await Pull(client, Ann, null))[^1].Cursor; byte[] content = lab.Service.Inspect(Ann).Single(i => i.Key == keys[0]).Mime;
        await client.DeleteFolderAsync(Ann, made.Id, default);
        var left = (await client.FoldersAsync(Ann, default)).Select(f => f.Id).ToList();
        s.Check(!left.Contains(made.Id) && !left.Contains(child.Id) && left.Contains(other.Id), "deleting a folder takes its subfolders and no other folder");
        s.Check(lab.Service.Inspect(Ann).Single(i => i.Key == keys[0]) is { Folder.Kind: FolderKind.Deleted } kept && kept.Mime.AsSpan().SequenceEqual(content), "its messages are in Deleted Items, unchanged");
        s.Check((await Pull(client, Ann, place)).SelectMany(p => p.Upserts).Any(h => h.Key == keys[0]), "and other sessions hear that they moved");
        var after = await rules.RulesAsync(Ann, default); s.Equal("False True", $"{after.Single(r => r.Id == bound.Id).Enabled} {after.Single(r => r.Id == free.Id).Enabled}", "a rule that filed mail there is off, and others stay on");
        s.Equal(MailError.NotFound, await Error(() => client.DeleteFolderAsync(Ann, made.Id, default)), "deleting it again says it's gone");
        foreach (var r in after) await rules.DeleteRuleAsync(Ann, r.Id, default);

        await client.ApplyAsync(new MailChange.SetFlag([keys[2]], new(FlagState.Flagged, null, lab.Clock.GetUtcNow().AddHours(1))), default);
        string before = (await lab.Headers(Ann)).Single(h => h.Key == keys[2]).Stamp;
        int nudged = 0;
        client.Changed += _ => nudged++;
        await lab.Pass(TimeSpan.FromMinutes(61));
        s.Check(nudged == 1 && (await lab.Headers(Ann)).Single(h => h.Key == keys[2]).Stamp != before, "a due reminder is announced");
        await lab.Pass(TimeSpan.FromMinutes(61));
        s.Equal(1, nudged, "a reminder is announced once");
        client.Changed += _ => throw new InvalidOperationException("A subscriber failed");
        s.Equal(SubmitOutcome.Accepted, (await lab.Send(lab.Mail(Ann, Ann))).Outcome, "a failing subscriber doesn't spoil a send");
    }

    static async Task Conflicts(Suite s)
    {
        await using var lab = await OpenAsync(s, "conflicts");
        await lab.Sent(lab.Mail(Eve, Ann));
        var key = lab.In(Ann).Single().Key;
        await using IMailProvider desktop = lab.Service.Connect(Ann), phone = lab.Service.Connect(Ann);
        var cursor = (await Pull(desktop, Ann, null))[^1].Cursor;
        await Pull(phone, Ann, null);
        string archive = await lab.Folder(Ann, FolderKind.Archive), deleted = await lab.Folder(Ann, FolderKind.Deleted);
        await phone.ApplyAsync(new MailChange.Move([key], archive), default);
        s.Equal(MailError.Conflict, (await desktop.ApplyAsync(new MailChange.Move([key], deleted), default)).Single().Error, "moving what another session just moved is a conflict");
        s.Equal(FolderKind.Archive, lab.Service.Inspect(Ann).Single().Folder.Kind, "the first change stands");
        s.Equal(true, (await desktop.ApplyAsync(new MailChange.SetUnread([key], false), default)).Single().Ok, "changing something else on the item isn't a conflict");
        s.Equal(true, (await desktop.ApplyAsync(new MailChange.Move([key], archive), default)).Single().Ok, "wanting the same result isn't a conflict");
        await Pull(desktop, Ann, cursor);
        s.Equal(true, (await desktop.ApplyAsync(new MailChange.Move([key], deleted), default)).Single().Ok, "after synchronising the change goes through");
        await phone.ApplyAsync(new MailChange.Purge([key]), default);
        s.Equal(1, lab.Service.Inspect(Ann).Count, "a stale session can't purge what another one moved");
        await Pull(phone, Ann, null);
        await phone.ApplyAsync(new MailChange.Purge([key]), default);
        s.Equal(MailError.NotFound, (await desktop.ApplyAsync(new MailChange.SetFlag([key], new(FlagState.Flagged)), default)).Single().Error, "changing what another session deleted reports that it's gone");
    }

    static async Task RulesAtWork(Suite s)
    {
        await using var lab = await OpenAsync(s, "rules");
        var client = lab.As(Ann);
        var rules = (IMailRules)client;
        var projects = (await client.CreateFolderAsync(Ann, null, "Projects", default)).Id;
        async Task<StoredItem> Try(RuleConditions when, RuleConditions? except, Submission mail, int order = 1)
        {
            foreach (var old in await rules.RulesAsync(Ann, default)) await rules.DeleteRuleAsync(Ann, old.Id, default);
            await rules.SaveRuleAsync(Ann, new("", "Test", true, order, when, except, new(MoveTo: projects)), default);
            await lab.Sent(mail);
            return lab.Service.Inspect(Ann).Where(i => i.Folder.Kind != FolderKind.Sent).MaxBy(i => i.Key.Id, StringComparer.Ordinal)!;
        }
        async Task<string> Pair(RuleConditions when, Submission hit, Submission miss) => $"{(await Try(when, null, hit)).Folder.Name} {(await Try(when, null, miss)).Folder.Name}";
        void Attach(MimeMessage m) => m.Body = new Multipart("mixed") { m.Body!, new MimePart("application", "pdf") { FileName = "a.pdf", Content = new MimeContent(new MemoryStream([1])) } };

        const string Split = "Projects Inbox"; static RuleWords Of(params string[] words) => new(words); static RulePeople People(params string[] all) => new(all.Select(a => new MailAddress("", a)));
        s.Equal(Split, await Pair(new(From: "EVE@"), lab.Mail(Eve, Ann), lab.Mail(Fay, Ann)), "a rule can match the sender");
        s.Equal(Split, await Pair(new(SubjectContains: "النسخة"), lab.Mail(Eve, Ann, "مراجعة النسخة العربية"), lab.Mail(Eve, Ann, "مراجعة")), "a rule can match Arabic words in the subject");
        s.Equal(Split, await Pair(new(BodyContains: "invoice"), lab.Mail(Eve, Ann, body: "The INVOICE is attached"), lab.Mail(Eve, Ann, "invoice")), "a rule can match the body only");
        s.Equal(Split, await Pair(new(SentTo: "ann.n@"), lab.Mail(Eve, "ann.n@north.example"), lab.Mail(Eve, Ann)), "a rule can match the address it was sent to");
        s.Equal(Split, await Pair(new(HasAttachment: true), lab.Mail(Eve, Ann, shape: Attach), lab.Mail(Eve, Ann)), "a rule can match attachments");
        s.Equal("Projects", (await Try(new(HasAttachment: false), null, lab.Mail(Eve, Ann))).Folder.Name, "a rule can match mail without attachments");
        s.Equal(Split, await Pair(new() { Anywhere = Of("offer", "proof", "عرض") }, lab.Mail(Eve, Ann, body: "The PROOF is attached"), lab.Mail(Eve, Ann, "Lunch")), "any one of several words is enough, in the subject or the text");
        s.Equal(Split, await Pair(new() { FromPeople = People(Eve, Bob) }, lab.Mail(Eve, Ann), lab.Mail(Fay, Ann)), "a rule can name exact senders");
        s.Equal("Inbox", (await Try(new() { FromPeople = People("eve") }, null, lab.Mail(Eve, Ann))).Folder.Name, "a part of an address isn't an exact sender");
        s.Equal(Split, await Pair(new() { SentToPeople = People(Bob) }, lab.Mail(Eve, Ann, cc: Bob), lab.Mail(Eve, Ann)), "a rule can name exact recipients, also in Cc");
        s.Equal(Split, await Pair(new() { HeaderContains = "list-id" }, lab.Mail(Eve, Ann, shape: m => m.Headers.Add("List-Id", "<news.south.example>")), lab.Mail(Eve, Ann)), "a rule can look into the internet headers");
        s.Equal(Split, await Pair(new() { Sensitivity = Sensitivity.Private }, lab.Mail(Eve, Ann, shape: m => m.Headers.Add("Sensitivity", "Private")), lab.Mail(Eve, Ann)), "a rule can match sensitivity");
        s.Equal(Split, await Pair(new() { Size = new(8, 64) }, lab.Mail(Eve, Ann, body: new string('a', 9000)), lab.Mail(Eve, Ann)), "a rule can match a size of at least so much");
        s.Equal("Inbox", (await Try(new() { Size = new(null, 1) }, null, lab.Mail(Eve, Ann, body: new string('a', 9000)))).Folder.Name, "and of at most so much");
        s.Equal(Split, await Pair(new() { Is = RuleTrait.ToMe }, lab.Mail(Eve, Ann), lab.Mail(Eve, Bob, cc: Ann)), "a rule can ask for me in To");
        s.Equal(Split, await Pair(new() { Is = RuleTrait.CcMe }, lab.Mail(Eve, Bob, cc: Ann), lab.Mail(Eve, Ann)), "a rule can ask for me in Cc");
        s.Equal("Projects", (await Try(new() { Is = RuleTrait.ToOrCcMe }, null, lab.Mail(Eve, Bob, cc: Ann))).Folder.Name, "or in either");
        s.Equal(Split, await Pair(new() { Is = RuleTrait.NotToMe }, lab.Mail(Eve, Bob, bcc: Ann), lab.Mail(Eve, Ann)), "or for mail that isn't addressed to me");
        s.Equal(Split, await Pair(new() { Is = RuleTrait.AutomaticReply }, lab.Mail(Eve, Ann, shape: m => m.Headers.Add("Auto-Submitted", "auto-replied")), lab.Mail(Eve, Ann)), "a rule can match automatic replies");
        s.Equal(Split, await Pair(new() { Is = RuleTrait.Forwarded }, lab.Mail(Eve, Ann, shape: m => m.Headers.Add("Auto-Submitted", "auto-forwarded")), lab.Mail(Eve, Ann)), "and what was forwarded automatically");
        void Sign(MimeMessage m) => m.Body = new Multipart("signed") { m.Body!, new MimePart("application", "pkcs7-signature") { Content = new MimeContent(new MemoryStream([1])) } };
        s.Equal(Split, await Pair(new() { Is = RuleTrait.Signed }, lab.Mail(Eve, Ann, shape: Sign), lab.Mail(Eve, Ann)), "and signed mail");
        s.Equal(Split, await Pair(new() { Is = RuleTrait.Encrypted }, lab.Mail(Eve, Ann, shape: m => m.Body = new MimePart("application", "pkcs7-mime") { Content = new MimeContent(new MemoryStream([1])) }), lab.Mail(Eve, Ann)), "and encrypted mail");
        s.Equal(Split, await Pair(new() { Requested = RuleRequest.FollowUp }, lab.Mail(Eve, Ann, shape: m => m.Headers.Add("X-Message-Flag", "Follow up")), lab.Mail(Eve, Ann, shape: m => m.Headers.Add("X-Message-Flag", "Review"))), "and what the sender flagged it for");
        s.Equal("Projects", (await Try(new() { Requested = RuleRequest.Any }, null, lab.Mail(Eve, Ann, shape: m => m.Headers.Add("X-Message-Flag", "Please sign")))).Folder.Name, "words of the sender's own are a request as well");
        s.Equal("Inbox", (await Try(new() { Is = RuleTrait.Voicemail }, null, lab.Mail(Eve, Ann))).Folder.Name, "a message that isn't of the kind stays");
        s.Equal("Inbox", (await Try(new(From: "eve") { Unknown = "{\"isSomethingNew\":true}" }, null, lab.Mail(Eve, Ann))).Folder.Name, "a rule with a condition nobody here knows never acts");
        s.Equal("Inbox Inbox Projects", string.Join(' ', (await Try(new(From: "eve"), new(SubjectContains: "private", BodyContains: "salary"), lab.Mail(Eve, Ann, "Private matter"))).Folder.Name,
            (await Try(new(From: "eve"), new(SubjectContains: "private", BodyContains: "salary"), lab.Mail(Eve, Ann, body: "Your salary"))).Folder.Name, (await Try(new(From: "eve"), new(SubjectContains: "private", BodyContains: "salary"), lab.Mail(Eve, Ann))).Folder.Name), "any one of several exceptions keeps mail out");
        s.Equal(Split, await Pair(new(Importance: Importance.High), lab.Mail(Eve, Ann, shape: m => m.Importance = MessageImportance.High), lab.Mail(Eve, Ann)), "a rule can match importance");
        s.Equal(Split, await Pair(new(OnlyToMe: true), lab.Mail(Eve, "ann.n@north.example"), lab.Mail(Eve, Ann, cc: Bob)), "a rule can match mail sent only to me, alias included");
        s.Equal(Split, await Pair(new(From: "eve", SubjectContains: "AR26"), lab.Mail(Eve, Ann, "AR26"), lab.Mail(Eve, Ann, "AR25")), "every condition has to match");
        s.Equal("Inbox Projects", $"{(await Try(new(From: "eve"), new(SubjectContains: "private"), lab.Mail(Eve, Ann, "Private matter"))).Folder.Name} {(await Try(new(From: "eve"), new(), lab.Mail(Eve, Ann))).Folder.Name}", "an exception keeps mail out and an empty exception doesn't");

        foreach (var old in await rules.RulesAsync(Ann, default)) await rules.DeleteRuleAsync(Ann, old.Id, default);
        string archive = await lab.Folder(Ann, FolderKind.Archive);
        await rules.SaveRuleAsync(Ann, new("", "Third", true, 3, new(), null, new(Category: "Never")), default);
        await rules.SaveRuleAsync(Ann, new("", "Second", true, 2, new(), null, new(Flag: true, Stop: true)), default);
        await rules.SaveRuleAsync(Ann, new("", "First", true, 1, new(), null, new(MarkRead: true, CopyTo: archive, Category: "Work", ForwardTo: Bob)), default);
        await rules.SaveRuleAsync(Ann, new("", "Off", false, 0, new(), null, new(Delete: true)), default);
        await lab.Sent(lab.Mail(Eve, Ann, "All actions", bcc: Fay));
        var item = lab.In(Ann)[^1];
        var header = await lab.Header(item);
        s.Equal("False Flagged Work", $"{item.Unread} {header.Flag.State} {string.Join(',', header.Categories)}", "rules run in order, stop when told to and skip the ones that are off");
        s.Equal(1, lab.In(Ann, FolderKind.Archive).Count, "a rule can copy");
        var forwarded = Open(lab.In(Bob)[^1]);
        s.Check(forwarded.From.Mailboxes.Single().Address == Ann && forwarded.BodyParts.Count() == 3 && ((MessagePart)forwarded.Attachments.Single()).Message!.Subject == "All actions", "a rule can forward, with the original attached");
        await rules.DeleteRuleAsync(Ann, (await rules.RulesAsync(Ann, default)).Single(r => r.Name == "Second").Id, default);
        await ((IMailRules)lab.As(Bob)).SaveRuleAsync(Bob, new("", "Back", true, 1, new(), null, new(ForwardTo: Ann)), default);
        int ann = lab.In(Ann).Count, bob = lab.In(Bob).Count;
        await lab.Sent(lab.Mail(Eve, Ann, "Loop?"));
        s.Equal($"{ann + 1} {bob + 1}", $"{lab.In(Ann).Count} {lab.In(Bob).Count}", "two mailboxes forwarding to each other don't loop");

        // The mailbox writes to itself, so its own Sent Items name the Bcc while the rule meets the copy that arrives.
        await rules.SaveRuleAsync(Ann, new("", "Share", true, 0, new(SubjectContains: "Secret copy"), null, new(ForwardTo: Cat) { RedirectTo = Cat }), default);
        await lab.Sent(lab.Mail(Ann, Ann, "Secret copy", bcc: Fay));
        s.Check(lab.In(Cat).Count == 2 && !lab.In(Cat).Any(i => Raw(i).Contains("fay@", StringComparison.OrdinalIgnoreCase)), "neither a forward nor a redirect reveals Bcc");

        foreach (var old in await rules.RulesAsync(Ann, default)) await rules.DeleteRuleAsync(Ann, old.Id, default); int fay = lab.In(Fay).Count, cat = lab.In(Cat).Count, held = lab.Service.Inspect(Ann).Count;
        await rules.SaveRuleAsync(Ann, new("", "Tidy", true, 1, new(SubjectContains: "Rich"), null, new() { Category = Of("Work", "Later"), SetImportance = Importance.High, ForwardAsFileTo = People(Fay), RedirectTo = People(Cat, Fay) }), default);
        await rules.SaveRuleAsync(Ann, new("", "By category", true, 2, new(Importance: Importance.High) { Category = "later" }, null, new(CopyTo: projects) { Purge = true }), default);
        await rules.SaveRuleAsync(Ann, new("", "Never", true, 3, new(), null, new(CopyTo: archive)), default);
        await lab.Sent(lab.Mail(Eve, Ann, "Rich"));
        var left = lab.Service.Inspect(Ann).Skip(held).ToList(); var tidy = await lab.Header(left.Single());
        s.Equal("Projects Work,Later High", $"{left[0].Folder.Name} {string.Join(',', tidy.Categories)} {tidy.Importance}", "a later rule meets the message as the earlier ones left it, and one deleted for good meets no more rules");
        var sent = Open(lab.In(Cat)[^1]); s.Equal((cat + 1, Eve, "Rich"), (lab.In(Cat).Count, sent.From.Mailboxes.Single().Address, sent.Subject), "a redirect arrives as it was, from its first sender");
        s.Equal((fay + 2, true), (lab.In(Fay).Count, lab.In(Fay).Skip(fay).Any(i => Open(i).Attachments.Any())), "forwarding as an attachment and redirecting both reach everybody named");
        await ((IMailRules)lab.As(Cat)).SaveRuleAsync(Cat, new("", "Back", true, 1, new(), null, new() { RedirectTo = People(Ann) }), default); cat = lab.In(Cat).Count;
        await lab.Sent(lab.Mail(Eve, Ann, "Rich again")); await lab.Service.AdvanceAsync();
        s.Equal(cat + 1, lab.In(Cat).Count, "two mailboxes redirecting to each other don't loop");

        await using var run = await OpenAsync(s, "run");
        foreach (var subject in new[] { "Keep", "File A", "File B" }) await run.Sent(run.Mail(Eve, Ann, subject));
        var now = (IMailRules)run.As(Ann);
        var rule = await now.SaveRuleAsync(Ann, new("", "File", false, 1, new(SubjectContains: "file"), null, new(MoveTo: await run.Folder(Ann, FolderKind.Archive))), default);
        s.Equal("Keep,File A,File B", string.Join(',', run.In(Ann).Select(i => Open(i).Subject)), "a rule that is off leaves arriving mail alone");
        s.Equal("Invalid Invalid NotFound Invalid NotFound", string.Join(' ', new[]
        {
            await Error(() => now.SaveRuleAsync(Ann, new("", " ", true, 1, new(), null, new(Flag: true)), default)), await Error(() => now.SaveRuleAsync(Ann, new("", "x", true, 1, new(), null, new()), default)),
            await Error(() => now.SaveRuleAsync(Ann, new("", "x", true, 1, new(), null, new(MoveTo: "f-none")), default)), await Error(() => now.SaveRuleAsync(Ann, new("", "x", true, 1, new(), null, new(ForwardTo: "x@company.com")), default)),
            await Error(() => now.DeleteRuleAsync(Ann, "r-none", default))
        }), "rules that can't work are refused");
        run.Restart();
        s.Equal(rule, (await ((IMailRules)run.As(Ann)).RulesAsync(Ann, default)).Single(), "rules survive a restart unchanged");
        var full = await ((IMailRules)run.As(Ann)).SaveRuleAsync(Ann, new("", "Full", false, 2, new(Of("a", "ب"), HasAttachment: true) { FromPeople = People(Eve), Size = new(1, null), Is = RuleTrait.ToMe | RuleTrait.Signed, Requested = RuleRequest.Call, Sensitivity = Sensitivity.Personal, Unknown = "{\"x\":1}" }, new() { Category = Of("A", "B") },
            new(MarkRead: true) { RedirectTo = new([new("Eve", Eve)]), SetImportance = Importance.Low, Purge = true }), default);
        run.Restart(); s.Equal(full, (await ((IMailRules)run.As(Ann)).RulesAsync(Ann, default))[1], "also one with everything in it");
        s.Equal((new RuleConditions(From: "bob", Importance: Importance.High), new RuleActions(ForwardTo: "kim@north.example", Category: "Print")), (System.Text.Json.JsonSerializer.Deserialize<RuleConditions>("{\"From\":\"bob\",\"Importance\":1}"), System.Text.Json.JsonSerializer.Deserialize<RuleActions>("{\"ForwardTo\":\"kim@north.example\",\"Category\":\"Print\"}")), "a rule kept by an earlier version is read as it was");
    }

    static async Task Replies(Suite s)
    {
        await using var lab = await OpenAsync(s, "replies");
        var client = (IAutomaticReplies)lab.As(Ann);
        var on = new AutomaticReplies(AutoReplyMode.On, null, null, "<p>Inside: غائبة</p>", "<p>Outside</p>", ExternalAudience.Everyone);
        string Texts(string account) => string.Join('|', lab.In(account).Select(i => Open(i).TextBody!.Trim()));
        s.Equal(AutoReplyMode.Off, (await client.AutomaticRepliesAsync(Ann, default)).Mode, "automatic replies start switched off");
        await lab.Sent(lab.Mail(Bob, Ann));
        s.Equal(0, lab.In(Bob).Count, "nothing is sent while they're off");
        await client.SetAutomaticRepliesAsync(Ann, on, default);
        for (int i = 0; i < 2; i++) { await lab.Sent(lab.Mail(Bob, Ann, "Question")); await lab.Sent(lab.Mail(Eve, Ann)); }
        s.Equal("Inside: غائبة", Texts(Bob), "a colleague gets the internal text once");
        s.Equal("Outside", Texts(Eve), "an outsider gets the external text once");
        var reply = Open(lab.In(Bob).Single());
        s.Check(reply.Subject == "Automatic reply: Question" && reply.Headers["Auto-Submitted"] == "auto-replied" && reply.InReplyTo!.StartsWith("lab."), "the reply is marked as automatic and names its original");
        await client.SetAutomaticRepliesAsync(Ann, on with { InternalHtml = "<p>New text</p>" }, default);
        await lab.Sent(lab.Mail(Bob, Ann));
        s.Equal(1, lab.In(Bob).Count, "correcting the text doesn't answer everyone again");
        await client.SetAutomaticRepliesAsync(Ann, on with { Mode = AutoReplyMode.Off }, default);
        await client.SetAutomaticRepliesAsync(Ann, on with { InternalHtml = "<p>New text</p>" }, default);
        await lab.Sent(lab.Mail(Bob, Ann));
        s.Equal("Inside: غائبة|New text", Texts(Bob), "switching them on again starts a new period");

        int cat = lab.In(Cat).Count;
        await lab.Sent(lab.Mail(Cat, "all@north.example"));
        await lab.Sent(lab.Mail(Cat, Ann, shape: m => m.Headers.Add("Precedence", "bulk")));
        await lab.Sent(lab.Mail(Cat, Ann, shape: m => m.Headers.Add("List-Id", "<news.north.example>")));
        await lab.Sent(lab.Mail(Cat, Ann, shape: m => m.Headers.Add("Auto-Submitted", "auto-generated")));
        s.Equal(cat + 1, lab.In(Cat).Count, "groups, lists, bulk mail and machines get no reply");
        int own = lab.In(Ann).Count;
        await lab.Sent(lab.Mail("ann.n@north.example", Ann, account: Ann));
        s.Equal(own + 1, lab.In(Ann).Count, "a mailbox doesn't answer itself");
        await ((IAutomaticReplies)lab.As(Bob)).SetAutomaticRepliesAsync(Bob, on, default);
        await client.SetAutomaticRepliesAsync(Ann, on with { Mode = AutoReplyMode.Off }, default);
        await client.SetAutomaticRepliesAsync(Ann, on, default);
        int stored = lab.In(Ann).Count + lab.In(Bob).Count;
        await lab.Sent(lab.Mail(Ann, Bob));
        s.Equal(stored + 2, lab.In(Ann).Count + lab.In(Bob).Count, "two absent people don't answer each other's replies");

        await using var plan = await OpenAsync(s, "schedule");
        var scheduled = (IAutomaticReplies)plan.As(Ann);
        s.Equal(MailError.Invalid, await Error(() => scheduled.SetAutomaticRepliesAsync(Ann, on with { Mode = AutoReplyMode.Scheduled, Start = Start.AddHours(3), End = Start }, default)), "a schedule that ends before it starts is refused");
        await scheduled.SetAutomaticRepliesAsync(Ann, on with { Mode = AutoReplyMode.Scheduled, Start = Start.AddHours(1), End = Start.AddHours(3), Audience = ExternalAudience.Contacts }, default);
        await plan.Sent(plan.Mail(Bob, Ann));
        s.Equal(0, plan.In(Bob).Count, "nothing is sent before the schedule starts");
        await plan.Pass(TimeSpan.FromHours(1));
        await ((IDirectory)plan.As(Ann)).SaveContactAsync(Ann, new(new("Fay", "FAY@south.example")), default);
        foreach (var person in new[] { Bob, Eve, Fay }) await plan.Sent(plan.Mail(person, Ann));
        s.Equal("1 0 1", $"{plan.In(Bob).Count} {plan.In(Eve).Count} {plan.In(Fay).Count}", "during the schedule colleagues and contacts are answered, strangers aren't");
        await plan.Pass(TimeSpan.FromHours(2));
        await plan.Sent(plan.Mail(Cat, Ann));
        s.Check(plan.In(Cat).Count == 0 && (await scheduled.AutomaticRepliesAsync(Ann, default)).Mode == AutoReplyMode.Off, "the schedule ends by itself at the exact time");
    }

    static async Task Recall(Suite s)
    {
        await using var lab = await OpenAsync(s, "recall");
        var recall = (IRecall)lab.As(Ann);
        var sent = await lab.Sent(lab.Mail(Ann, Bob, "Wrong file", cc: $"{Eve}, ghost@north.example", bcc: Cat));
        await lab.As(Bob).ApplyAsync(new MailChange.SetUnread([lab.In(Bob).Single().Key], false), default);
        await lab.As(Cat).ApplyAsync(new MailChange.Move([lab.In(Cat).Single().Key], await lab.Folder(Cat, FolderKind.Archive)), default);
        s.Equal(null, await recall.RecallObstacleAsync(sent, default), "a message to colleagues can be recalled");
        var before = lab.Service.Inspect(Cat).Single();
        var cursor = (await Pull(lab.As(Cat), Cat, null))[^1].Cursor;
        var status = await recall.RecallAsync(sent, false, default);
        static string Outcomes(RecallStatus? r) => string.Join(' ', r!.Recipients.OrderBy(x => x.Recipient.Address, StringComparer.Ordinal).Select(x => x.Outcome));
        s.Equal("Pending Pending NotEligible NotEligible", Outcomes(status), "a recall starts pending inside and not eligible outside");
        s.Check(!status.Finished && lab.In(Cat, FolderKind.Archive).Count == 1, "nothing is removed until the service processes it");
        int reports = lab.In(Ann).Count;
        await lab.Pass(TimeSpan.FromMinutes(1));
        s.Equal("AlreadyRead Recalled NotEligible NotEligible", Outcomes(await recall.RecallStatusAsync(sent, default)), "unread copies are recalled wherever they were filed, and read ones are left");
        s.Check(lab.In(Bob).Count == 1 && lab.Service.Inspect(Cat).Count == 0 && lab.In(Eve).Count == 1, "the stores agree with the report");
        var report = lab.In(Ann)[^1];
        s.Check(lab.In(Ann).Count == reports + 1 && Open(report).Subject == "Message Recall Report for message [Wrong file]" && Open(report).TextBody!.Contains("Recalled from 1 of 4 recipients"), "one report arrives with the result");
        s.Equal(ItemKind.RecallReport, (await lab.Header(report)).Kind, "the list shows it as a recall report");
        await lab.Pass(TimeSpan.FromMinutes(1));
        s.Equal(reports + 1, lab.In(Ann).Count, "the report isn't repeated");
        s.Check((await recall.RecallObstacleAsync(sent, default))!.Contains("already") && await Error(() => recall.RecallAsync(sent, true, default)) == MailError.Rejected, "a message can't be recalled twice");
        s.Equal(before.Key.Id, (await Pull(lab.As(Cat), Cat, cursor)).Single().Removed.Single(), "a recalled message disappears from the recipient's next sync");

        var opened = await lab.Sent(lab.Mail(Ann, Bob, "Opened"));
        await lab.As(Bob).ApplyAsync(new MailChange.SetUnread([lab.In(Bob)[^1].Key], false), default);
        await recall.RecallAsync(opened, true, default);
        await lab.As(Ann).ApplyAsync(new MailChange.Purge([opened]), default);
        await lab.Pass(TimeSpan.FromMinutes(1));
        s.Check(lab.In(Bob).All(i => Open(i).Subject != "Opened") && Open(lab.In(Ann)[^1]).Subject == "Message Recall Report for message [Opened]", "with the choice to delete read copies, a read message goes too, even if the sent item is deleted meanwhile");

        await lab.Sent(lab.Mail(Cat, Bob, "Cat's own"));
        var copied = await lab.Sent(lab.Mail(Ann, Bob, "Same id", shape: m => m.MessageId = Open(lab.In(Bob)[^1]).MessageId!));
        await recall.RecallAsync(copied, true, default);
        await lab.Pass(TimeSpan.FromMinutes(1));
        s.Equal("Cat's own", string.Join('|', lab.In(Bob).Select(i => Open(i).Subject).Where(x => x is "Cat's own" or "Same id")), "a recall can't remove somebody else's message that has the same id");

        s.Check((await recall.RecallObstacleAsync(await lab.Sent(lab.Mail(Ann, Eve)), default))!.Contains("organisation"), "mail that only went outside can't be recalled");
        var waiting = await lab.Sent(lab.Mail(Ann, Bob, defer: lab.Clock.GetUtcNow().AddDays(1)));
        s.Check((await recall.RecallObstacleAsync(waiting, default))!.Contains("delayed send"), "a delayed message points to cancelling the send instead");
        s.Check((await recall.RecallObstacleAsync(lab.In(Ann)[0].Key, default))!.Contains("you sent"), "received mail can't be recalled");

        var stuck = await lab.Sent(lab.Mail(Ann, Bob, "Stuck", cc: Cat));
        lab.Faults.DenyMailbox(Bob);
        await recall.RecallAsync(stuck, false, default);
        await lab.Pass(TimeSpan.FromMinutes(5));
        s.Equal("Pending Recalled", Outcomes(await recall.RecallStatusAsync(stuck, default)), "a mailbox that can't be reached stays pending while others finish");
        lab.Restart();
        lab.Faults.DenyMailbox(Bob);
        recall = (IRecall)lab.As(Ann);
        await lab.Pass(TimeSpan.FromHours(24));
        s.Check(await recall.RecallStatusAsync(stuck, default) is { Finished: true } ended && Outcomes(ended) == "Failed Recalled", "after a day of trying it's reported as failed, across a restart");
    }

    static async Task Directory(Suite s)
    {
        await using var lab = await OpenAsync(s, "people");
        var people = (IDirectory)lab.As(Ann);
        var saved = await people.SaveContactAsync(Ann, new(new("Zoë Çelik", "zoe@south.example"), "Editor", "South", Notes: "Prefers tea"), default);
        s.Equal(saved, (await people.ContactsAsync(Ann, default)).Single(), "a contact is stored in full");
        s.Equal("zoe@south.example", string.Join(',', (await people.FindPeopleAsync(Ann, "celik", 10, default)).Select(p => p.Address.Address)), "people are found without typing accents");
        s.Equal("Bob North", (await people.FindPeopleAsync(Ann, "bo", 10, default)).First().Address.Name, "colleagues are found by the start of their name");
        s.Equal(0, (await people.FindPeopleAsync(Ann, "fay", 10, default)).Count, "strangers outside the organisation aren't in the directory");
        var group = (await people.FindPeopleAsync(Ann, "every", 10, default)).Single();
        s.Check(group is { Group: true, Members.Count: 3 }, "groups are listed with their members");
        s.Equal(2, (await people.FindPeopleAsync(Ann, "north", 2, default)).Count, "the limit is kept");
        await people.SaveContactAsync(Ann, saved with { Title = "Senior Editor" }, default);
        s.Equal("Senior Editor", (await people.ContactsAsync(Ann, default)).Single().Title, "a contact can be changed");
        s.Equal(0, (await ((IDirectory)lab.As(Bob)).ContactsAsync(Bob, default)).Count, "contacts belong to one mailbox");
        await people.DeleteContactAsync(Ann, saved.Id!, default);
        s.Equal("0 NotFound NotFound", $"{(await people.ContactsAsync(Ann, default)).Count} {await Error(() => people.DeleteContactAsync(Ann, saved.Id!, default))} {await Error(() => people.SaveContactAsync(Ann, saved, default))}", "a deleted contact is gone");
    }
}
