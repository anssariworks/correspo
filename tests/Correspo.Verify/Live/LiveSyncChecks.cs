using System.Collections.Concurrent;
using System.Diagnostics;
using Correspo.Live;

namespace Correspo.Verify;

/// <summary>The whole provider against a fictional Outlook: folders, sync, content, recovery and scheduling.</summary>
public sealed class LiveSyncChecks : IChecks
{
    public string Area => "Live sync";
    public int Minimum => 69;

    /// <summary>What a store would hold after applying every page in order.</summary>
    sealed class Copy
    {
        public Dictionary<string, MessageHeader> Items { get; } = [];
        public List<SyncPage> Pages { get; } = [];
        public string? Cursor;
        public async Task<Copy> SyncAsync(OutlookProvider provider, string account, Action<SyncPage>? each = null, CancellationToken cancel = default)
        {
            Pages.Clear();
            await foreach (var page in provider.SyncAsync(account, Cursor, cancel))
            {
                if (page.Reset) Items.Clear();
                foreach (var h in page.Upserts) Items[h.Key.Id] = h;
                foreach (var id in page.Removed) Items.Remove(id);
                Cursor = page.Cursor;
                Pages.Add(page);
                each?.Invoke(page);
            }
            return this;
        }
    }

    static async Task<MailError?> ErrorOf(Func<Task> act) { try { await act(); return null; } catch (MailException e) { return e.Error; } }

    public async Task RunAsync(Suite suite)
    {
        await Folders(suite);
        await FirstSync(suite);
        await Incremental(suite);
        await Content(suite);
        await Outbox(suite);
        await People(suite);
        await Recovery(suite);
        await Refusal(suite);
        await Scheduling(suite);
    }

    static async Task Folders(Suite suite)
    {
        var world = new FakeWorld();
        world.Session.Mount(new(world.Wire, "BB01", "Public", 2));
        var shared = world.Session.Mount(new(world.Wire, "CC01", "Studio", 1));
        shared.Values[Tag.Owner] = new byte[] { 9, 9 };
        shared.Values[Tag.RecordKey] = Enumerable.Repeat((byte)3, 16).ToArray();
        world.Session.Book["0909"] = world.Entry("Studio", "/o=ExampleOrg/cn=studio", "studio@meridian.example");
        await using var provider = world.Provider();
        var accounts = await provider.AccountsAsync(default);
        suite.Check(accounts.Count == 2 && accounts.All(a => a.Name != "Public"), "public folders are left out");
        suite.Check(accounts[0] is { Shared: false } own && own.Address == new MailAddress("Omar Nasser", "omar@meridian.example") && own.IsSelf("O.Nasser@meridian.example") && own.Identities.Count == 2, "the owner's aliases are known");
        suite.Check(accounts[1] is { Shared: true, Address.Address: "studio@meridian.example" }, "a shared mailbox keeps its own address");
        suite.Check(!accounts.Any(a => a.Id.Contains("AA01") || a.Id.Contains('@')) && accounts.Select(a => a.Id).Distinct().Count() == 2, "account ids are distinct and reveal nothing");

        var folders = await provider.FoldersAsync(accounts[0].Id, default);
        suite.Check(folders.Select(f => f.Name).Order(StringComparer.Ordinal).SequenceEqual(new[] { "Deleted Items", "Drafts", "Inbox", "No class", "Outbox", "Sent Items", "مشاريع" }.Order(StringComparer.Ordinal)), "only mail folders are listed", string.Join(", ", folders.Select(f => f.Name)));
        FolderKind Kind(string name) => folders.Single(f => f.Name == name).Kind;
        suite.Check((Kind("Inbox"), Kind("Sent Items"), Kind("Drafts"), Kind("Deleted Items"), Kind("مشاريع")) == (FolderKind.Inbox, FolderKind.Sent, FolderKind.Drafts, FolderKind.Deleted, FolderKind.Other), "well-known folders are recognised by id, not by name");
        suite.Check(folders.Single(f => f.Name == "مشاريع").ParentId == world.Inbox.Id && folders.Single(f => f.Name == "Inbox").ParentId == null, "subfolders know their parent");
        suite.Check(!world.Wire.Threads.IsEmpty && world.Wire.Threads.Count == 1 && world.Wire.Threads.Single() is { Value: ApartmentState.STA } only && only.Key != Environment.CurrentManagedThreadId, "one dedicated STA thread makes every call");
        suite.Equal(MailError.NotFound, await ErrorOf(() => provider.FoldersAsync("outlook-unknown", default)), "an unknown mailbox is reported as not found");
    }

    static async Task FirstSync(Suite suite)
    {
        var world = new FakeWorld();
        for (int i = 0; i < 730; i++) world.Mail(world.Inbox, "Cove Energy | AR26 | Design route " + i, i);
        for (int i = 0; i < 30; i++) world.Mail(world.Projects, "Meridian Bank | AR26 | " + i, i);
        world.Mail(world.Sent, "Sent", 900, from: FakeWorld.MyPath);
        world.Mail(world.Deleted, "Dentist", 1, "IPM.Appointment");
        var rich = world.Mail(world.Inbox, "Proof", 1000);
        rich.Values[Tag.SenderType] = rich.Values[Tag.FromType] = "EX";
        rich.Values[Tag.SenderAddress] = rich.Values[Tag.FromAddress] = FakeWorld.LaylaPath;
        rich.Values[Tag.SenderEntry] = rich.Values[Tag.FromEntry] = new byte[] { 7 };
        world.Session.Book["07"] = world.Entry("Layla Haddad", FakeWorld.LaylaPath, "layla@cove.example");
        rich.Values[Tag.ReplyNames] = "Desk";
        rich.Replies.Add(world.Someone("Desk", "desk@cove.example"));
        rich.People.AddRange([world.Someone("Sara", "sara@cove.example", 2), world.Someone("Hidden", "hidden@cove.example", 3)]);
        rich.Values[Tag.HasAttachments] = true;
        rich.Files.Add(File(world, 0, "AR26 تقرير.pdf", [1, 2, 3]));
        rich.Files.Add(File(world, 1, "logo.png", [4], hidden: true));

        await using var provider = world.Provider();
        string account = (await provider.AccountsAsync(default))[0].Id;
        var copy = new Copy();
        MessageHeader? quick = null, first = null;
        await copy.SyncAsync(provider, account, page => { first ??= page.Upserts[0]; quick ??= page.Upserts.FirstOrDefault(h => h.Key.Id == rich.Id); });
        var pages = copy.Pages;
        suite.Check(copy.Items.Count == 762 && copy.Items.Values.Count(h => h.FolderId == world.Inbox.Id) == 731, "every message in every mail folder arrives once", copy.Items.Count.ToString());
        suite.Check(copy.Items.Values.All(h => h.Subject != "Dentist"), "an appointment in Deleted Items is not mail");
        suite.Check(pages[0].Reset && pages.Skip(1).All(p => !p.Reset), "only the first page of a fresh start resets");
        suite.Check(pages[^1] is { More: false } end && end.Done == end.Total && pages.SkipLast(1).All(p => p.More && p.Done <= p.Total), "progress ends complete, and only on the last page");
        suite.Check(pages.All(p => p.Upserts.Count <= MailSync.Page) && pages[0].Upserts.Count == MailSync.FirstPage, "pages are bounded and the first is small");
        suite.Check(first?.Key.Id == rich.Id && pages[0].Upserts.Zip(pages[0].Upserts.Skip(1)).All(p => p.First.Received >= p.Second.Received), "newest mail comes first");
        suite.Check(quick is { AttachmentNames.Count: 0, From.Address: "" } && quick.From.Name == "Layla Haddad" && quick.To.Single().Name == "Omar Nasser", "the quick row shows names and never a directory path");
        var full = copy.Items[rich.Id];
        suite.Check(full.From.Address == "layla@cove.example" && full.To.Single().Address == "omar@meridian.example" && full.Cc.Single().Address == "sara@cove.example" && full.Bcc.Single().Address == "hidden@cove.example" && full.ReplyTo.Single().Address == "desk@cove.example", "the opened item supplies real addresses in their roles");
        suite.Check(full.AttachmentNames.SequenceEqual(["AR26 تقرير.pdf"]), "attachment names leave out inline pictures");
        suite.Check(copy.Items.Values.All(h => h.To.All(a => a.Address.Contains('@'))), "every message ends up with addresses, not just names");
        suite.Check(copy.Items.Values.Single(h => h.Subject == "Sent") is { Outgoing: true, From.Address: "omar@meridian.example" }, "own sent mail carries the owner's SMTP address");
        suite.Equal(1, world.Wire.Log.Count(m => m == "GetAddressEntryFromID"), "a directory address is looked up once");

        // Stop halfway, then carry on from the last cursor in a new process.
        var half = new Copy();
        using var stop = new CancellationTokenSource();
        try { await half.SyncAsync(provider, account, _ => { if (half.Pages.Count == 3) stop.Cancel(); }, stop.Token); } catch (OperationCanceledException) { }
        int reached = half.Items.Count;
        await using var second = world.Provider();
        await second.AccountsAsync(default);
        await half.SyncAsync(second, account);
        suite.Check(reached is > 100 and < 762 && half.Items.Count == 762 && !half.Pages.Any(p => p.Reset) && half.Items.Values.All(h => h.To.All(a => a.Address != "")), "an interrupted sync resumes from its cursor and completes", $"{reached} then {half.Items.Count}");
    }

    static async Task Incremental(Suite suite)
    {
        var world = new FakeWorld();
        var items = Enumerable.Range(0, 60).Select(i => world.Mail(world.Inbox, "Item " + i, i)).ToArray();
        await using var provider = world.Provider();
        string account = (await provider.AccountsAsync(default))[0].Id;
        var copy = await new Copy().SyncAsync(provider, account);
        world.Wire.Log.Clear();
        await copy.SyncAsync(provider, account);
        suite.Check(copy.Pages is [{ More: false, Upserts.Count: 0, Removed.Count: 0 }] && !world.Wire.Log.Contains("GetItemFromID"), "nothing changed means one empty page and no item opened");

        items[5].Values[Tag.Flags] = 0; // read state alone, with the modification time untouched
        items[7].Values[Tag.FlagStatus] = 2; items[7].Values[Tag.Modified] = FakeWorld.Start.AddDays(1);
        world.Inbox.Take(items[9]);
        var late = world.Mail(world.Inbox, "Arrived with an old date", -5000);
        await copy.SyncAsync(provider, account);
        suite.Check(copy.Pages.SelectMany(p => p.Upserts).Select(h => h.Key.Id).ToHashSet().SetEquals([items[5].Id, items[7].Id, late.Id]), "only changed and new items are sent again");
        suite.Check(copy.Items[items[5].Id].Unread && copy.Items[items[7].Id].Flag.State == FlagState.Flagged, "read state and flag changes arrive");
        suite.Check(copy.Pages.SelectMany(p => p.Removed).SequenceEqual([items[9].Id]) && copy.Items.Count == 60, "a removed item is reported by its exact id");

        // The same id in another folder, as in a data file, then a new id, as in Exchange.
        world.Inbox.Take(items[11]); world.Projects.Put(items[11]);
        await copy.SyncAsync(provider, account);
        suite.Check(copy.Items[items[11].Id].FolderId == world.Projects.Id && copy.Pages.All(p => p.Removed.Count == 0), "a moved item that keeps its id is never reported as gone");
        string old = items[12].Id;
        world.Inbox.Take(items[12]); items[12].Values[Tag.LongId] = world.ItemId(); world.Projects.Put(items[12]);
        await copy.SyncAsync(provider, account);
        suite.Check(!copy.Items.ContainsKey(old) && copy.Items[items[12].Id].FolderId == world.Projects.Id, "a moved item with a new id replaces the old one");

        world.Inbox.Children.Remove(world.Projects);
        await copy.SyncAsync(provider, account);
        suite.Check(copy.Items.Count == 58 && copy.Items.Values.All(h => h.FolderId == world.Inbox.Id), "a removed folder takes its messages with it", copy.Items.Count.ToString());

        world.Inbox.HideRows = true;
        world.Mail(world.Inbox, "Trigger", 9999);
        string before = copy.Cursor!;
        suite.Check(await ErrorOf(() => copy.SyncAsync(provider, account)) == MailError.Rejected && copy.Items.Count == 58, "a folder that lists nothing although it has mail is a problem, not a mass removal");
        world.Inbox.HideRows = false;
        await copy.SyncAsync(provider, account);
        suite.Check(copy.Items.Count == 59, "and the next sync catches up");

        copy.Cursor = before[..^50];
        await copy.SyncAsync(provider, account);
        suite.Check(copy.Pages[0].Reset && copy.Items.Count == 59, "a damaged cursor starts over cleanly");

        var other = world.Provider();
        world.Inbox.Take(items[20]);
        await copy.SyncAsync(other, account);
        suite.Check(!copy.Items.ContainsKey(items[20].Id) && copy.Items.Count == 58, "removals are found after a restart, from the cursor alone");
        await other.DisposeAsync();

        for (int i = 0; i < 70; i++) world.Mail(world.Inbox, "Burst " + i, 100 + i);
        var broken = world.Mail(world.Inbox, "Damaged", 500);
        world.Wire.Hook = m => { if (m == "Recipients") throw FakeWire.Error(0x80004005); };
        await copy.SyncAsync(provider, account);
        world.Wire.Hook = null;
        suite.Check(copy.Items.Count == 129 && copy.Items[broken.Id].Subject == "Damaged" && copy.Pages[^1].More == false, "items Outlook can't open still appear from their rows", copy.Items.Count.ToString());
    }

    static FakeAttachment File(FakeWorld world, int number, string name, byte[]? data, bool hidden = false, int method = 1, string? cid = null) => new(world.Wire)
    {
        Exported = data,
        Values = { [Tag.AttachNumber] = number, [Tag.AttachMethod] = method, [Tag.AttachLongName] = name, [Tag.AttachSize] = data?.Length ?? 0, [Tag.AttachHidden] = hidden, [Tag.AttachContentId] = cid, [Tag.AttachData] = method == 1 ? data : null }
    };

    static async Task Content(Suite suite)
    {
        var world = new FakeWorld();
        var html = world.Mail(world.Inbox, "Html"); var rich = world.Mail(world.Inbox, "Rich"); var plain = world.Mail(world.Inbox, "Plain"); var meeting = world.Mail(world.Inbox, "Meeting", type: "IPM.Schedule.Meeting.Request");
        var report = world.Inbox.Put(new(world.Wire) { Report = true, Plain = "Delivery has failed", Values = { [Tag.LongId] = world.ItemId(), [Tag.Class] = "REPORT.IPM.Note.NDR", [Tag.Flags] = 1, [Tag.Modified] = FakeWorld.Start, [Tag.DisplayTo] = "ghost@cove.example", [Tag.NativeBody] = 3 } });
        html.Html = "<p dir=rtl>مرحبا</p><img src=\"cid:chart@1\">"; html.Values[Tag.HasAttachments] = true;
        var data = Enumerable.Range(0, 70_000).Select(i => (byte)(i * 31)).ToArray();
        html.Files.AddRange([File(world, 0, "chart.png", [1], cid: "chart@1"), File(world, 1, "عقد.docx", data), File(world, 2, "Nested", [5, 6, 7], method: 5), File(world, 3, "Plan.xlsx", null, method: 7)]);
        html.Files[3].Values[Tag.AttachUrl] = "https://files.cove.example/plan";
        rich.Values[Tag.NativeBody] = 2; rich.Rtf = "{\\rtf1 x}"u8.ToArray(); rich.Plain = "x";
        plain.Values[Tag.NativeBody] = 1; plain.Plain = "نص عادي"; plain.Html = "<p>generated</p>";
        meeting.Html = null; meeting.Rtf = "{\\rtf1\\fromhtml1 y}"u8.ToArray(); meeting.Plain = "y";
        await using var provider = world.Provider();
        string account = (await provider.AccountsAsync(default))[0].Id;
        MessageKey Key(FakeItem item) => new(account, item.Id);

        var h = await provider.ContentAsync(Key(html), default);
        suite.Check(h is { Native: BodyFormat.Html, Rtf: null, Mime: null } && h.Html == html.Html && h.InternetHeaders == "Received: from relay.example", "HTML arrives unaltered with its transport headers");
        suite.Check(h.Attachments.Select(a => (a.Name, a.Inline, a.Kind)).SequenceEqual([("chart.png", true, AttachmentKind.File), ("عقد.docx", false, AttachmentKind.File), ("Nested.msg", false, AttachmentKind.Message), ("Plan.xlsx", false, AttachmentKind.CloudLink)])
            && h.Attachments[0].ContentId == "chart@1" && h.Attachments[3].Url == "https://files.cove.example/plan", "attachments keep order, names, inline mapping and links");
        var r = await provider.ContentAsync(Key(rich), default);
        suite.Check(r is { Native: BodyFormat.RichText, Html: null, Text: "x" } && r.Rtf!.SequenceEqual(rich.Rtf), "native RTF is returned as the original bytes");
        var p = await provider.ContentAsync(Key(plain), default);
        suite.Check(p is { Native: BodyFormat.PlainText, Html: null, Rtf: null, Text: "نص عادي" }, "plain text is not dressed up as HTML");
        var m = await provider.ContentAsync(Key(meeting), default);
        suite.Check(m is { Native: BodyFormat.RichText, Text: "y" } && m.Rtf!.SequenceEqual(meeting.Rtf), "a meeting item falls back to the RTF that wraps its HTML");
        var d = await provider.ContentAsync(Key(report), default);
        suite.Check(d is { Native: BodyFormat.PlainText, Text: "Delivery has failed" }, "a delivery report reads as text");
        var copy = await new Copy().SyncAsync(provider, account);
        suite.Check(copy.Items[report.Id] is { Kind: ItemKind.DeliveryReport } bounced && bounced.To.Single().Address == "ghost@cove.example", "a report keeps its recipient line although it has no recipient list");

        suite.Check((await provider.AttachmentAsync(Key(html), h.Attachments[1].Id, default)).SequenceEqual(data), "attachment bytes are exact");
        var nested = await provider.AttachmentAsync(Key(html), h.Attachments[2].Id, default);
        string exported = html.Files[2].ExportedTo!;
        suite.Check(nested.SequenceEqual(new byte[] { 5, 6, 7 }) && !System.IO.File.Exists(exported) && !Directory.Exists(Path.GetDirectoryName(exported)) && !exported.Contains("Nested"), "an embedded message passes through a private file that is gone afterwards");
        suite.Check(await ErrorOf(() => provider.AttachmentAsync(Key(html), h.Attachments[3].Id, default)) == MailError.NotSupported && await ErrorOf(() => provider.AttachmentAsync(Key(html), "77", default)) == MailError.NotFound
            && await ErrorOf(() => provider.AttachmentAsync(Key(html), "../x", default)) == MailError.NotFound && await ErrorOf(() => provider.ContentAsync(new(account, "00FF"), default)) == MailError.NotFound, "links, unknown attachments and unknown items are explained");
    }

    /// <summary>Outlook stops sending a queued message as soon as a program opens it.</summary>
    static async Task Outbox(Suite suite)
    {
        var world = new FakeWorld();
        world.Mail(world.Inbox, "Ordinary");
        await using var provider = world.Provider();
        string account = (await provider.AccountsAsync(default))[0].Id;
        var opened = new ConcurrentQueue<string>();
        world.Session.Opened = opened.Enqueue;
        var waiting = world.Mail(world.Outbox, "Waiting to go", 5);
        var copy = await new Copy().SyncAsync(provider, account);
        var later = world.Mail(world.Outbox, "Delayed until tomorrow", 6);
        await copy.SyncAsync(provider, account);
        suite.Check(copy.Items.Count == 3 && copy.Items[waiting.Id] is { Outgoing: true, Subject: "Waiting to go" } && copy.Items.ContainsKey(later.Id), "messages waiting in the Outbox are listed");
        await Task.Delay(1100);
        suite.Check(await ErrorOf(() => provider.ContentAsync(new(account, waiting.Id), default)) == MailError.NotSupported && await ErrorOf(() => provider.AttachmentAsync(new(account, later.Id), "0", default)) == MailError.NotSupported, "reading one is declined with a reason");
        suite.Check(opened.Count == 1 && !opened.Contains(waiting.Id) && !opened.Contains(later.Id), "a message waiting to be sent is never opened", $"{opened.Count} opened");
    }

    static async Task People(Suite suite)
    {
        var world = new FakeWorld();
        FakeItem Contact(string name, string? mail, string? second = null, string type = "IPM.Contact") => world.Contacts.Put(new(world.Wire)
        {
            Values = { [Tag.LongId] = world.ItemId(), [Tag.Class] = type, [Tag.Name] = name, [Tag.Email1Type] = "SMTP", [Tag.Email1] = mail, [Tag.Email2Type] = second == null ? null : "SMTP", [Tag.Email2] = second, [Tag.Company] = "Cove Energy", [Tag.Flags] = 1, [Tag.Mobile] = "+000" }
        });
        Contact("José Álvarez", "jose@cove.example", "j.alvarez@cove.example"); Contact("سارة العلي", "sara@cove.example"); Contact("No address", null);
        Contact("Design team", null, type: "IPM.DistList").People.Add(world.Someone("Sara", "sara@cove.example"));
        await using var provider = world.Provider();
        string account = (await provider.AccountsAsync(default))[0].Id;
        var all = await provider.ContactsAsync(account, default);
        suite.Check(all.Count == 5 && all.Count(p => p.Address.Name == "José Álvarez") == 2 && all.Select(p => p.Id).Distinct().Count() == 5 && all.Single(p => p.Address.Address == "sara@cove.example") is { Company: "Cove Energy", Phone: "+000" }, "contacts arrive with one entry per address", all.Count.ToString());
        suite.Check(all.Single(p => p.Group).Members!.Single().Address == "sara@cove.example", "a contact group lists its members");
        suite.Check((await provider.FindPeopleAsync(account, "jose alv", 10, default)).Count == 2 && (await provider.FindPeopleAsync(account, "سارة", 10, default)).Count == 1 && (await provider.FindPeopleAsync(account, "cove", 1, default)).Count == 1 && (await provider.FindPeopleAsync(account, "  ", 10, default)).Count == 0,
            "people are found without accents, in Arabic, and within the limit");
    }

    static async Task Recovery(Suite suite)
    {
        var world = new FakeWorld { Running = false };
        var item = world.Mail(world.Inbox, "Hello");
        await using var provider = world.Provider(TimeSpan.FromMilliseconds(40));
        var states = new ConcurrentQueue<Connection>(); var changed = new ConcurrentQueue<string>();
        provider.ConnectionChanged += states.Enqueue; provider.Changed += changed.Enqueue;
        var refusal = await Assert(() => provider.AccountsAsync(default));
        suite.Check(refusal is { Error: MailError.Offline } && refusal.Message.EndsWith('.'), "without Outlook the provider is offline and says so");
        await suite.Until(() => provider.Connection == Connection.Offline, "offline");
        world.Running = true;
        await suite.Until(() => provider.Connection == Connection.Online && !changed.IsEmpty, "reconnection");
        suite.Check(states.Last() == Connection.Online && changed.First().StartsWith("outlook-"), "when Outlook opens the provider connects and asks for a sync");
        string account = (await provider.AccountsAsync(default))[0].Id;
        var copy = await new Copy().SyncAsync(provider, account);
        await Task.Delay(150); changed.Clear(); await Task.Delay(300);
        bool quiet = changed.IsEmpty;
        item.Values[Tag.Flags] = 0;
        await suite.Until(() => !changed.IsEmpty, "a change notice");
        suite.Check(quiet && changed.First() == account, "polling stays quiet until something changes");
        await copy.SyncAsync(provider, account);
        world.Inbox.Add(new(world.Wire, FakeWorld.FolderId(40), "New folder"));
        await Task.Delay(100); changed.Clear();
        await suite.Until(() => !changed.IsEmpty, "a new folder notice");
        suite.Equal(account, changed.First(), "a new folder is noticed too");

        var key = new MessageKey(account, item.Id);
        int failures = 1;
        world.Wire.Hook = m => { if (m == "HTMLBody" && Interlocked.Decrement(ref failures) >= 0) throw FakeWire.Error(0x800706BA); };
        suite.Check((await provider.ContentAsync(key, default)).Html!.Contains("Hello"), "a dropped connection is re-made and the read repeated");
        async Task<MailException?> Fail(uint code) { world.Wire.Hook = m => { if (m == "HTMLBody") throw FakeWire.Error(code); }; return await Assert(() => provider.ContentAsync(key, default)); }
        var denied = await Fail(0x80004004);
        suite.Check(denied is { Error: MailError.AccessDenied } && !System.Text.RegularExpressions.Regex.IsMatch(denied.Message, "Trust|setting|security|allow access", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "a guard refusal is explained without suggesting weaker security");
        var busy = await Fail(0x80010001); var gone = await Fail(0x800706BA); var odd = await Fail(0x80004005);
        suite.Check((busy?.Error, gone?.Error, odd?.Error) == (MailError.Timeout, MailError.Offline, MailError.Rejected), "busy, closed and unknown failures are told apart");
        suite.Check(new[] { denied, busy, gone, odd }.All(e => !e!.ToString().Contains("secret") && !e.ToString().Contains("someone@")), "Outlook's own error text never surfaces");

        // The connection breaks between two table reads.
        for (int i = 0; i < 1200; i++) world.Mail(world.Inbox, "More " + i, i);
        int reads = 0;
        world.Wire.Hook = m => { if (m == "GetArray" && Interlocked.Increment(ref reads) == 4) throw FakeWire.Error(0x80010108); };
        string cursor = copy.Cursor!;
        var error = await ErrorOf(() => copy.SyncAsync(provider, account));
        world.Wire.Hook = null;
        suite.Check(error == MailError.Offline && copy.Pages.All(p => p.Removed.Count == 0), "a break halfway through a folder stops the sync and removes nothing", error?.ToString());
        await copy.SyncAsync(provider, account);
        suite.Check(copy.Items.Count == 1201, "the following sync completes", copy.Items.Count.ToString());

        async Task<MailException?> Assert(Func<Task> act) { try { await act(); return null; } catch (MailException e) { return e; } }
    }

    /// <summary>Each guarded read may put a question on the user's screen, so a refusal ends the reads nobody asked for.</summary>
    static async Task Refusal(Suite suite)
    {
        var world = new FakeWorld();
        var item = world.Mail(world.Inbox, "Hello");
        await using var provider = world.Provider(TimeSpan.FromMilliseconds(40));
        string account = (await provider.AccountsAsync(default))[0].Id;
        var copy = await new Copy().SyncAsync(provider, account);
        int asked = 0;
        world.Wire.Hook = m => { if (m == "PropertyAccessor") { Interlocked.Increment(ref asked); throw FakeWire.Error(0x80004004); } };
        await suite.Until(() => asked > 0, "the first refusal");
        await Task.Delay(100);
        int before = asked, pings = world.Wire.Log.Count(m => m == "Type");
        await Task.Delay(500);
        suite.Check(asked == before && before < 4 && world.Wire.Log.Count(m => m == "Type") > pings, "after a refusal polling asks for nothing guarded again, but still sees that Outlook is there", $"{before} then {asked}");
        world.Wire.Hook = m => { if (m == "HTMLBody") throw FakeWire.Error(0x80004004); };
        await copy.SyncAsync(provider, account);
        suite.Equal(MailError.AccessDenied, await ErrorOf(() => provider.ContentAsync(new(account, item.Id), default)), "one message that can't be opened is refused");
        var changed = new ConcurrentQueue<string>(); provider.Changed += changed.Enqueue;
        await Task.Delay(120); changed.Clear();
        item.Values[Tag.Flags] = 0;
        await suite.Until(() => !changed.IsEmpty, "a change notice after a sync that worked");
        suite.Equal(account, changed.First(), "but new mail is still noticed once a sync has worked again");
    }

    static async Task Scheduling(Suite suite)
    {
        var order = new ConcurrentQueue<string>();
        using var hold = new ManualResetEventSlim();
        await using (var thread = new OutlookThread(TimeProvider.System, () => order.Enqueue("farewell")))
        {
            // The thread is busy before anything else is asked of it. On a loaded PC it may need a moment to begin.
            using var begun = new ManualResetEventSlim(); var blocker = thread.RunAsync(Lane.Background, _ => { begun.Set(); hold.Wait(); return 0; }, default); await suite.Until(() => begun.IsSet, "the first piece of work");
            Task Add(Lane lane, string name, CancellationToken cancel = default) => thread.RunAsync(lane, _ => { order.Enqueue(name); return 0; }, cancel);
            using var cancelled = new CancellationTokenSource();
            var first = Add(Lane.Background, "sync"); var middle = Add(Lane.Normal, "folders"); var older = Add(Lane.Visible, "older message"); var dropped = Add(Lane.Visible, "dropped", cancelled.Token); var newest = Add(Lane.Visible, "newest message");
            await suite.Until(() => thread.Urgent, "queued work");
            var clock = Stopwatch.StartNew();
            cancelled.Cancel();
            try { await dropped; } catch (OperationCanceledException) { }
            suite.Check(dropped.IsCanceled && clock.ElapsedMilliseconds < 500, "a cancelled request returns at once even while Outlook is busy");
            hold.Set();
            await Task.WhenAll(first, middle, older, newest, blocker);
            suite.Check(order.SequenceEqual(["newest message", "older message", "folders", "sync"]), "the newest visible message goes first and cancelled work never runs", string.Join(", ", order));

            hold.Reset();
            var again = thread.RunAsync(Lane.Visible, _ => { hold.Wait(); return 0; }, default);
            order.Clear();
            var starving = Add(Lane.Background, "sync");
            await Task.Delay(1700);
            var urgent = Add(Lane.Visible, "message");
            hold.Set();
            await Task.WhenAll(again, starving, urgent);
            suite.Equal("sync", order.First(), "syncing is not starved by a stream of messages");
            order.Clear();
        }
        suite.Check(order.SequenceEqual(["farewell"]), "closing releases Outlook on its own thread");

        var world = new FakeWorld();
        for (int i = 0; i < 400; i++) world.Mail(world.Inbox, "Long " + i, i);
        var provider = world.Provider();
        string account = (await provider.AccountsAsync(default))[0].Id;
        world.Wire.Hook = m => { if (m == "Recipients") Thread.Sleep(4); };
        double slowest = 0; string? wrong = null;
        using var stop = new CancellationTokenSource();
        var sync = new Copy().SyncAsync(provider, account, cancel: stop.Token);
        await Task.Delay(200);
        for (int i = 0; i < 25; i++)
        {
            var target = world.Inbox.Items[i * 7];
            var clock = Stopwatch.StartNew();
            var raw = await provider.ContentAsync(new(account, target.Id), default);
            slowest = Math.Max(slowest, clock.Elapsed.TotalMilliseconds);
            if (raw.Html != target.Html) wrong = target.Id;
        }
        suite.Check(!sync.IsCompleted && wrong == null && slowest < 400, "messages open promptly and correctly during a sync", $"slowest {slowest:N0} ms, sync finished {sync.IsCompleted}");
        await provider.DisposeAsync();
        await provider.DisposeAsync();
        bool ended = false;
        try { await sync; } catch (Exception e) when (e is ObjectDisposedException or OperationCanceledException or MailException) { ended = true; }
        bool closed = false;
        try { await provider.AccountsAsync(default); } catch (ObjectDisposedException) { closed = true; }
        suite.Check(ended && closed, "closing during a sync ends it, and later calls fail cleanly");
    }
}
