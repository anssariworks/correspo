using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Correspo.Live;

namespace Correspo.Verify;

/// <summary>
/// Read-only checks against the real mailbox, on request only (CORRESPO_LIVE=1). They print counts, sizes, times and yes or no.
/// Nothing from the mailbox appears in a message, an id or a file.
/// </summary>
public sealed class LiveMailboxChecks : IChecks
{
    static bool Enabled => Environment.GetEnvironmentVariable("CORRESPO_LIVE") == "1";
    public string Area => "Live mailbox";
    public int Minimum => Enabled ? 20 : 0;
    public TimeSpan Limit => TimeSpan.FromMinutes(20);
    public int Order => 200;

    /// <summary>A second, independent way to look, so the provider isn't checked against itself. It can only fetch values and look items up.</summary>
    sealed class Peek
    {
        readonly object session = Get(RunningOutlook.Attach()!, "Session")!;
        public static object? Get(object target, string name) => Run(target, name, BindingFlags.GetProperty);
        static object? Run(object target, string name, BindingFlags kind, params object?[] args)
        {
            try { return target.GetType().InvokeMember(name, kind, null, target, args); }
            catch (TargetInvocationException e) { throw new InvalidOperationException($"Outlook refused {name} ({e.InnerException?.HResult:X8})"); } // never its own text
        }
        public IEnumerable<object> Stores() { var all = Get(session, "Stores")!; for (int i = 1; i <= (int)Get(all, "Count")!; i++) yield return Run(all, "Item", BindingFlags.InvokeMethod, i)!; }
        public object Item(string id, string store) => Run(session, "GetItemFromID", BindingFlags.InvokeMethod, id, store)!;
        public object Folder(string id, string store) => Run(session, "GetFolderFromID", BindingFlags.InvokeMethod, id, store)!;
        public static object? Property(object target, string tag) => Run(Get(target, "PropertyAccessor")!, "GetProperty", BindingFlags.InvokeMethod, tag);
        public static object Attachment(object item, int index) => Run(Get(item, "Attachments")!, "Item", BindingFlags.InvokeMethod, index)!;
        /// <summary>Read state and modification time of every item in a folder.</summary>
        public Dictionary<string, (bool Read, DateTime Modified)> States(string folder, string store)
        {
            var table = Run(Folder(folder, store), "GetTable", BindingFlags.InvokeMethod)!;
            var columns = Get(table, "Columns")!;
            Run(columns, "RemoveAll", BindingFlags.InvokeMethod);
            foreach (var tag in new[] { Tag.LongId, Tag.EntryId, Tag.Flags, Tag.Modified }) Run(columns, "Add", BindingFlags.InvokeMethod, tag);
            var states = new Dictionary<string, (bool, DateTime)>();
            while (!(bool)Get(table, "EndOfTable")!)
            {
                var block = (Array)Run(table, "GetArray", BindingFlags.InvokeMethod, 500)!;
                for (int r = 0; r < block.GetLength(0); r++)
                    states[Convert.ToHexString((block.GetValue(r, 0) ?? block.GetValue(r, 1)) as byte[] ?? [])] = (((int)block.GetValue(r, 2)! & 1) != 0, (DateTime)block.GetValue(r, 3)!);
            }
            return states;
        }
    }

    public async Task RunAsync(Suite suite)
    {
        if (!Enabled) { suite.Untested("the real mailbox", "Set CORRESPO_LIVE=1 to read it through classic Outlook."); return; }
        var check = OutlookProvider.Check();
        if (!check.Running) { suite.Untested("the real mailbox", check.Message); return; }

        suite.Equal(Architecture.Arm64, RuntimeInformation.ProcessArchitecture, "this process is native ARM64");
        suite.Check(check is { Installed: true, Running: true }, "classic Outlook is installed and running");
        var clock = Stopwatch.StartNew();
        await using var provider = new OutlookProvider(TimeProvider.System);
        var accounts = await provider.AccountsAsync(default);
        suite.Metric("connect and list accounts", $"{clock.ElapsedMilliseconds} ms");
        suite.Check(provider.Connection == Connection.Online && accounts.Count > 0 && accounts.All(a => Mapping.IsSmtp(a.Address.Address)), "connects, and every mailbox has an SMTP address");
        suite.Metric("mailboxes", accounts.Count.ToString());

        var peek = new Peek();
        // The provider and the peek list the same stores. They are paired by the store the first folder says it belongs to.
        var stores = peek.Stores().Where(s => (int)Peek.Get(s, "ExchangeStoreType")! != 2).Select(s => (string)Peek.Get(s, "StoreID")!).ToArray();
        List<(MailFolder Folder, string Store)> folders = [];
        clock.Restart();
        var listed = new List<IReadOnlyList<MailFolder>>();
        foreach (var account in accounts) listed.Add(await provider.FoldersAsync(account.Id, default));
        suite.Metric("list folders", $"{listed.Sum(l => l.Count)} mail folders in {clock.ElapsedMilliseconds} ms");
        foreach (var list in listed.Where(l => l.Count > 0))
        {
            string store = stores.First(s => { try { return Peek.Get(peek.Folder(list[0].Id, s), "StoreID") as string == s; } catch (InvalidOperationException) { return false; } });
            folders.AddRange(list.Select(f => (f, store)));
        }
        suite.Check(new[] { FolderKind.Inbox, FolderKind.Sent, FolderKind.Drafts, FolderKind.Deleted }.All(k => listed[0].Count(f => f.Kind == k) == 1), "the main mailbox has one each of Inbox, Sent, Drafts and Deleted");

        var before = folders.ToDictionary(f => f.Folder.Id, f => peek.States(f.Folder.Id, f.Store));
        int UnreadNow() => folders.Sum(f => (int)Peek.Get(peek.Folder(f.Folder.Id, f.Store), "UnReadItemCount")!);
        int unread = UnreadNow();

        // First sync of everything.
        var items = new Dictionary<MessageKey, MessageHeader>();
        var cursors = new Dictionary<string, string>();
        double firstPage = 0, rowsDone = 0; int pages = 0; bool bounded = true;
        clock.Restart();
        foreach (var account in accounts)
            await foreach (var page in provider.SyncAsync(account.Id, null, default))
            {
                pages++;
                bounded &= page.Upserts.Count <= MailSync.Page;
                if (firstPage == 0 && page.Upserts.Count > 0) firstPage = clock.Elapsed.TotalMilliseconds;
                int had = items.Count;
                foreach (var h in page.Upserts) items[h.Key] = h;
                foreach (var id in page.Removed) items.Remove(new(account.Id, id));
                if (items.Count > had) rowsDone = clock.Elapsed.TotalMilliseconds;
                cursors[account.Id] = page.Cursor;
            }
        suite.Metric("first page of messages", $"{firstPage:N0} ms");
        suite.Metric("all rows listed", $"{items.Count} messages in {rowsDone:N0} ms");
        suite.Metric("addresses and attachment names complete", $"{clock.Elapsed.TotalSeconds:N1} s, {pages} pages");
        suite.Metric("cursor", $"{cursors.Values.Sum(c => c.Length) / 1024.0:N0} KB");
        int mismatched = 0, notMail = 0;
        foreach (var (folder, store) in folders)
        {
            int expected = (int)Peek.Get(Peek.Get(peek.Folder(folder.Id, store), "Items")!, "Count")!, got = items.Values.Count(h => h.FolderId == folder.Id);
            // Appointments, contacts and tasks in Deleted Items are left out on purpose, so they are counted separately.
            int other = before[folder.Id].Keys.Count(id => !items.ContainsKey(new(folder.Account, id)) && !Mapping.IsMail(Peek.Property(peek.Item(id, store), Tag.Class) as string ?? ""));
            notMail += other;
            if (got + other != expected) mismatched++;
        }
        suite.Check(mismatched == 0 && items.Count > 0 && bounded, "every folder's message count matches Outlook's own", $"{mismatched} of {folders.Count} folders differ");
        suite.Metric("calendar, contact and task items left out", notMail.ToString());

        var people = items.Values.SelectMany(h => h.To.Concat(h.Cc).Concat(h.Bcc).Concat(h.ReplyTo).Append(h.From)).ToArray();
        suite.Check(people.All(p => !Mapping.IsDirectoryPath(p.Address) && !Mapping.IsDirectoryPath(p.Name) && (p.Address == "" || p.Address.Contains('@'))), "no directory path appears as a name or address");
        suite.Metric("people without an SMTP address", $"{people.Count(p => p.Address == "")} of {people.Length}");
        suite.Check(items.Values.Where(h => h.FolderId == listed[0].Single(f => f.Kind == FolderKind.Sent).Id && h.Kind == ItemKind.Mail && !h.Draft).All(h => h.Outgoing && h.From.Address != ""), "sent mail is outgoing and has an author");
        suite.Check(items.Values.Count(h => h.InternetMessageId.StartsWith('<') && h.InternetMessageId.EndsWith('>')) > items.Count * 0.9 && items.Values.Count(h => h.ConversationId != null) > items.Count * 0.9, "nearly all messages have a whole message id and a conversation id");

        clock.Restart();
        var second = new List<SyncPage>();
        await foreach (var page in provider.SyncAsync(accounts[0].Id, cursors[accounts[0].Id], default)) second.Add(page);
        suite.Metric("sync with nothing new", $"{clock.ElapsedMilliseconds} ms");
        suite.Check(second.Count == 1 && !second[0].More && !second[0].Reset, "a second sync has nothing to add", $"{second.Count} pages, {second.Sum(p => p.Upserts.Count)} changed");
        await using (var fresh = new OutlookProvider(TimeProvider.System))
        {
            clock.Restart();
            int resent = 0; bool reset = false;
            await foreach (var page in fresh.SyncAsync(accounts[0].Id, second[^1].Cursor, default)) { resent += page.Upserts.Count + page.Removed.Count; reset |= page.Reset; }
            suite.Metric("full check of every folder after a restart", $"{clock.ElapsedMilliseconds} ms");
            suite.Check(resent == 0 && !reset, "a restarted provider carries on from the cursor", $"{resent} sent again");
        }

        // Twenty bodies, spread over the mailbox, each compared with Outlook's own view of the same item.
        string home = folders.First(f => f.Folder.Account == accounts[0].Id).Store;
        var mail = items.Values.Where(h => h.Key.Account == accounts[0].Id && h.Kind == ItemKind.Mail).OrderByDescending(h => h.Received).ToArray();
        var sample = Enumerable.Range(0, 20).Select(i => mail[i * (mail.Length - 1) / 19]).DistinctBy(h => h.Key).ToArray();
        (bool, DateTime) State(string id) { var item = peek.Item(id, home); return ((bool)Peek.Get(item, "UnRead")!, (DateTime)Peek.Get(item, "LastModificationTime")!); }
        var states = sample.Select(h => State(h.Key.Id)).ToArray();
        List<double> times = []; int loaded = 0, sameBody = 0, sameTime = 0, sameUnread = 0;
        for (int i = 0; i < sample.Length; i++)
        {
            clock.Restart();
            var raw = await provider.ContentAsync(sample[i].Key, default);
            times.Add(clock.Elapsed.TotalMilliseconds);
            var item = peek.Item(sample[i].Key.Id, home);
            if ((raw.Html ?? raw.Text) != null || raw.Rtf != null) loaded++;
            if (raw.Native == BodyFormat.Html ? raw.Html == Peek.Get(item, "HTMLBody") as string : raw.Native == BodyFormat.PlainText ? raw.Text == Peek.Get(item, "Body") as string : raw.Rtf!.SequenceEqual((byte[])Peek.Get(item, "RTFBody")!)) sameBody++;
            if (Math.Abs(((DateTime)Peek.Get(item, "ReceivedTime")! - sample[i].Received.DateTime).TotalSeconds) < 61) sameTime++;
            if ((bool)Peek.Get(item, "UnRead")! == sample[i].Unread) sameUnread++;
        }
        times.Sort();
        suite.Metric("open a message", $"median {times[times.Count / 2]:N0} ms, slowest {times[^1]:N0} ms");
        suite.Equal(20, loaded, "twenty bodies load");
        suite.Equal(20, sameBody, "each body is identical to the one Outlook holds");
        suite.Equal(20, sameTime, "received times match Outlook's local times");
        suite.Equal(20, sameUnread, "read state matches Outlook's");

        // Attachments.
        var withFiles = mail.Where(h => h.AttachmentNames.Count > 0).Take(15).ToArray();
        int agree = 0, inline = 0, mapped = 0;
        (MessageHeader Header, AttachmentInfo Info)? pick = null;
        foreach (var h in withFiles)
        {
            var raw = await provider.ContentAsync(h.Key, default);
            if (raw.Attachments.Where(a => !a.Inline).Select(a => a.Name).SequenceEqual(h.AttachmentNames)) agree++;
            inline += raw.Attachments.Count(a => a.Inline);
            mapped += raw.Attachments.Count(a => a.Inline && a.ContentId != null && raw.Html?.Contains("cid:" + a.ContentId, StringComparison.OrdinalIgnoreCase) == true);
            if (raw.Attachments.FirstOrDefault(a => a is { Inline: false, Kind: AttachmentKind.File, Size: > 1000 and < 30_000_000 }) is { } file) pick ??= (h, file);
        }
        suite.Check(withFiles.Length > 0 && agree == withFiles.Length, "attachment names in the list match the opened messages", $"{agree} of {withFiles.Length}");
        suite.Metric("inline pictures the body refers to", $"{mapped} of {inline}");
        if (pick is { } chosen)
        {
            clock.Restart();
            var bytes = await provider.AttachmentAsync(chosen.Header.Key, chosen.Info.Id, default);
            suite.Metric("fetch one attachment", $"{bytes.Length / 1024:N0} KB in {clock.ElapsedMilliseconds} ms");
            var own = (byte[])Peek.Property(Peek.Attachment(peek.Item(chosen.Header.Key.Id, home), int.Parse(chosen.Info.Id) + 1), Tag.AttachData)!;
            suite.Check(bytes.Length > 0 && bytes.AsSpan().SequenceEqual(own) && bytes.Length <= chosen.Info.Size, "one attachment's bytes and length are exact", $"{bytes.Length} read, {own.Length} expected, {chosen.Info.Size} listed");
        }
        else suite.Untested("one attachment's bytes", "No message in the sample has an ordinary file.");
        if (mail.FirstOrDefault(h => h.AttachmentNames.Any(n => n.EndsWith(".msg", StringComparison.OrdinalIgnoreCase))) is { } parent)
        {
            var nested = (await provider.ContentAsync(parent.Key, default)).Attachments.First(a => a.Name.EndsWith(".msg", StringComparison.OrdinalIgnoreCase));
            var bytes = await provider.AttachmentAsync(parent.Key, nested.Id, default);
            suite.Check(bytes.AsSpan().StartsWith<byte>([0xD0, 0xCF, 0x11, 0xE0]) && !Directory.EnumerateDirectories(Path.GetTempPath(), "correspo-*").Any(), "an attached message is a real Outlook message file and leaves nothing behind", $"{bytes.Length} bytes");
        }
        else suite.Untested("an attached message", "No message in the mailbox carries one.");
        suite.Metric("contacts", (await provider.ContactsAsync(accounts[0].Id, default)).Count.ToString());

        // Opening messages while a complete sync runs.
        using (var stop = new CancellationTokenSource())
        {
            int seen = 0;
            var busy = Task.Run(async () => { try { await foreach (var page in provider.SyncAsync(accounts[0].Id, null, stop.Token)) seen += page.Upserts.Count; } catch (OperationCanceledException) { } });
            await suite.Until(() => Volatile.Read(ref seen) > 0, "the sync to start", 30);
            List<double> during = [];
            foreach (var h in sample) { clock.Restart(); await provider.ContentAsync(h.Key, default); during.Add(clock.Elapsed.TotalMilliseconds); }
            during.Sort();
            suite.Metric("open a message during a sync", $"median {during[during.Count / 2]:N0} ms, slowest {during[^1]:N0} ms");
            suite.Check(!busy.IsCompleted && during[during.Count / 2] < 1000, "messages open promptly during a full sync");
            stop.Cancel();
            await busy;
        }

        // Nothing may have changed. Only items present both times are compared, since real mail keeps arriving.
        suite.Check(sample.Select(h => State(h.Key.Id)).SequenceEqual(states), "UnRead and LastModificationTime are identical on every opened item");
        int touched = 0, altered = 0;
        foreach (var (folder, store) in folders)
        {
            var after = peek.States(folder.Id, store);
            foreach (var (id, state) in before[folder.Id]) if (after.TryGetValue(id, out var now)) { touched++; if (now != state) altered++; }
        }
        suite.Check(altered == 0 && touched > 0, "read state and modification time are identical for every item in the mailbox", $"{altered} of {touched} differ");
        suite.Metric("items compared before and after", touched.ToString());
        suite.Equal(unread, UnreadNow(), "the total unread count is unchanged");
    }
}
