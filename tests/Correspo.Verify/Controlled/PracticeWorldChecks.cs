using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Correspo.Controlled;
using MimeKit;
using MimeKit.Tnef;
using static Correspo.Verify.ControlledLab;

namespace Correspo.Verify;

/// <summary>The practice world as its owner finds it, and the generated history used for load tests.</summary>
sealed class PracticeWorldChecks : IChecks
{
    static readonly DateTimeOffset Now = new(2026, 10, 14, 8, 0, 0, TimeSpan.Zero);
    const string Sam = "sam.haddad@northline.example", Reports = "reports@northline.example", Freelance = "sam@haddad.example";
    static readonly string[] Owner = [Sam, Reports, Freelance];
    public string Area => "Practice world";
    public int Minimum => 54;

    public async Task RunAsync(Suite s)
    {
        await Content(s);
        await AnyDay(s);
        await Load(s);
    }

    sealed record Letter(StoredItem Item, MimeMessage Mime)
    {
        public string Subject => Mime.Subject ?? "";
        public string From => Mime.From.Mailboxes.FirstOrDefault()?.Address ?? "";
        public string Text => Mime.TextBody ?? "";
        public IEnumerable<MimePart> Files => Mime.BodyParts.OfType<MimePart>().Where(p => p.IsAttachment);
    }

    static byte[] Bytes(MimePart part)
    {
        using var stream = new MemoryStream();
        part.Content!.DecodeTo(stream);
        return stream.ToArray();
    }

    static async Task Content(Suite s)
    {
        var clock = new LabClock(Now);
        var folder = s.Folder("practice");
        var watch = Stopwatch.StartNew();
        var world = await PracticeWorld.CreateAsync(folder, clock);
        s.Metric("Building the practice world", watch.ElapsedMilliseconds + " ms");
        try
        {
            await using var client = world.Connect();
            var accounts = await client.AccountsAsync(default);
            s.Equal($"{Sam}/Northline Reporting/False {Reports}/Northline Reports/True {Freelance}/Haddad Editing/False", string.Join(' ', accounts.Select(a => $"{a.Id}/{a.Name}/{a.Shared}")), "the owner has two accounts and a shared mailbox");
            s.Check(accounts[0].Identities.Any(i => i.Address.Address == "sam@northline.example") && accounts[0].Identities.Any(i => i is { SharedMailbox: Reports, OnBehalf: false }), "the owner can send from the alias and the shared mailbox");

            var all = Owner.SelectMany(world.Inspect).Select(i => new Letter(i, Open(i))).ToList();
            var mail = all.Where(l => l.Item.Key.Account == Sam).ToList();
            static string Bare(string subject) => Regex.Replace(subject, @"^((re|fwd?|accepted|tentative|declined|updated|cancelled|new time proposed|undeliverable|read|delivered): ?)+", "", RegexOptions.IgnoreCase);
            int subjects = all.Select(l => Bare(l.Subject)).Distinct().Count();
            s.Metric("Messages and subjects", $"{all.Count} in {subjects}");
            s.Check(all.Count is >= 240 and <= 300 && subjects is >= 50 and <= 75, "about 260 messages in about 55 subjects", $"{all.Count} in {subjects}");
            s.Check(all.All(l => l.Item.Received <= Now && l.Item.Received > Now.AddDays(-130)), "everything lies in the last four months and nothing in the future");
            s.Equal(0, all.Count(l => l.Item.Folder.Kind is FolderKind.Drafts or FolderKind.Outbox), "there are no drafts and nothing waits to be sent");
            string[] exact = ["Cove Energy | AR26 | Design route 03", "Meridian Bank | AR26 | Arabic content review", "Re: Fwd: Cove Energy | AR26 | Design route 03", "مراجعة النسخة العربية | AR26 | الفصل المالي"];
            s.Equal("", string.Join(" / ", exact.Where(e => mail.All(l => l.Subject != e))), "the required subjects are there to the letter");

            // The chain about route 03, followed by its references.
            var root = mail.Where(l => l.Subject == exact[0]).MinBy(l => l.Item.Received)!;
            var chain = mail.Where(l => l == root || l.Mime.References.Contains(root.Mime.MessageId!)).OrderBy(l => l.Item.Received).ToList();
            s.Check(chain.Count is >= 40 and < 60, "one chain has more than forty messages", chain.Count.ToString());
            s.Equal(1, (await Headers(client, Sam)).Where(h => chain.Any(l => l.Item.Key == h.Key)).Select(h => h.ConversationId).Distinct().Count(), "that chain is a single conversation");
            var v4 = chain.Last(l => l.From == Sam && l.Files.Any(f => f.FileName == "Cove_AR26_Route03_v4.pdf"));
            var approval = chain.Single(l => l.From == "dana.whitfield@cove.example" && l.Mime.InReplyTo == v4.Mime.MessageId);
            var correction = chain.Single(l => l.From == "marcus.oyelaran@cove.example" && l.Mime.InReplyTo == v4.Mime.MessageId);
            var comment = chain.Single(l => l.From == "priya.raman@northline.example" && l.Mime.InReplyTo == v4.Mime.MessageId);
            s.Check(Regex.IsMatch(approval.Text, "approve", RegexOptions.IgnoreCase) && correction.Item.Received > approval.Item.Received, "the client lead approves and another contact corrects something afterwards");
            s.Check(comment.Mime.Headers["Sensitivity"] == "Company-Confidential" && comment.Mime.GetRecipients().Single().Address == Sam, "the internal comment is confidential and went to the owner only");
            s.Check(world.AccountIds.Where(a => !Owner.Contains(a) && a != "priya.raman@northline.example").SelectMany(world.Inspect).All(i => Open(i).MessageId != comment.Mime.MessageId), "no client holds a copy of the internal comment");

            var proofs = all.SelectMany(l => l.Files).Where(f => f.FileName!.StartsWith("Cove_AR26_Route03_v")).GroupBy(f => f.FileName!).ToDictionary(g => g.Key, g => g.Select(f => Convert.ToHexString(Bytes(f))).Distinct().ToList());
            string[] versions = ["Cove_AR26_Route03_v3.pdf", "Cove_AR26_Route03_v3_FINAL.pdf", "Cove_AR26_Route03_v4.pdf"];
            s.Check(versions.All(v => proofs[v].Count == 1) && versions.Select(v => proofs[v][0]).Distinct().Count() == 3, "the three proofs have different contents, and each is always the same file");

            var twins = mail.Where(l => Bare(l.Subject) == "AR26 | Final sign-off").ToList();
            s.Equal("harbour.example solaria.example", string.Join(' ', twins.Select(l => l.Mime.GetRecipients().Concat(l.Mime.From.Mailboxes).Select(a => a.Address.Split('@')[1]).First(d => d is "harbour.example" or "solaria.example")).Distinct().Order()), "two clients use the same subject");
            s.Equal(2, twins.Select(l => l.Mime.References.FirstOrDefault() ?? l.Mime.MessageId).Distinct().Count(), "those two chains are unrelated");
            s.Check(mail.Count(l => l.Subject.Trim().Length == 0) >= 3, "some messages have no subject");

            var files = all.SelectMany(l => l.Files).GroupBy(f => f.FileName!).Select(g => (Name: g.Key, Data: Bytes(g.First()))).ToList();
            s.Equal("", string.Join(", ", files.Where(f => !Sound(f.Name, f.Data)).Select(f => f.Name)), "every attached PDF, Word, Excel and PNG file is well formed");
            s.Check(new[] { ".pdf", ".docx", ".xlsx", ".png" }.All(e => files.Any(f => f.Name.EndsWith(e))) && files.Any(f => f.Name.Length > 200) && files.Any(f => Regex.IsMatch(f.Name, @"\p{IsArabic}")), "attachments cover each kind, a very long name and an Arabic name");

            var rich = mail.SelectMany(l => l.Mime.BodyParts).OfType<TnefPart>().Single();
            using (var opened = rich.LoadTnefMessage())
            {
                var names = opened.Attachments.Select(a => a.FileName).ToList();
                s.Equal("Board pack wording.docx", string.Join(',', names), "winmail.dat holds its file");
            }
            var wrapped = mail.Single(l => l.Mime.BodyParts.OfType<TnefPart>().Any());
            var content = await client.ContentAsync(wrapped.Item.Key, default);
            s.Check(content.Attachments.Single().Name == "Board pack wording.docx" && Sound("x.docx", await client.AttachmentAsync(wrapped.Item.Key, content.Attachments.Single().Id, default)), "the file inside winmail.dat can be opened through the provider");

            var html = mail.Select(l => (Letter: l, Html: l.Mime.HtmlBody ?? "")).ToList();
            s.Check(html.Any(h => h.Html.Contains("rowspan") && h.Html.Contains("colspan")), "a financial table has merged cells");
            s.Check(html.Any(h => Regex.IsMatch(h.Html, "<li[^>]*>[^§]*?<(ul|ol)")), "a list is nested");
            s.Check(html.Any(h => h.Html.Contains("dir=\"rtl\"") && Regex.IsMatch(h.Html, "[A-Za-z]{4}.*\\p{IsArabic}{3}", RegexOptions.Singleline)), "a message mixes Arabic and English with right-to-left paragraphs");
            s.Check(html.Count(h => Regex.IsMatch(h.Html, "<img[^>]+src=\"https://[^\"]+\\.example/")) >= 4, "newsletters load remote pictures from reserved addresses");
            s.Check(mail.Any(l => l.Mime.Body is TextPart { IsPlain: true }), "some messages are plain text only");
            s.Check(html.Any(h => h.Html.Contains("https://files.northline.example/")), "a message links to a cloud file");
            var branded = html.First(h => h.Letter.From == Sam && h.Html.Contains("cid:logo@northline.example"));
            s.Check(branded.Html.Contains("cid:divider@northline.example") && branded.Html.Contains("font-style:italic") && branded.Letter.Mime.BodyParts.OfType<MimePart>().Count(p => p.ContentId is "logo@northline.example" or "divider@northline.example") == 2, "the branded signature has its logo, divider and italic tagline");
            s.Check(mail.Any(l => l.Mime.BodyParts.OfType<MessagePart>().Any(p => p.IsAttachment)), "a message is attached to another one");
            s.Equal("m.oyelaran@cove.example", string.Join(',', mail.SelectMany(l => l.Mime.BodyParts.OfType<MessageDeliveryStatus>()).SelectMany(d => d.StatusGroups.Skip(1)).Select(g => g["Final-Recipient"]!.Split(' ')[1])), "a message to an old address came back");

            var cids = html.SelectMany(h => Regex.Matches(h.Html, "cid:([^\"]+)").Select(m => (h.Letter, Id: m.Groups[1].Value))).ToList();
            s.Equal(0, cids.Count(c => c.Letter.Mime.BodyParts.All(p => p.ContentId != c.Id)), "every inline picture is present in its message");
            // Addresses in headers, bodies and calendars, and every web address.
            var texts = world.AccountIds.SelectMany(world.Inspect).Select(Open).SelectMany(m => m.BodyParts.OfType<TextPart>().Select(p => p.Text).Append(string.Join(' ', m.Headers.Select(h => h.Value)))).ToList();
            var hosts = texts.SelectMany(t => Regex.Matches(t, @"(?:https?://|[\w.+-]@)([A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+)").Select(m => m.Groups[1].Value.ToLowerInvariant())).Distinct().Where(h => !Regex.IsMatch(h, @"\.(example|test|invalid)$|(^|\.)example\.(com|net|org)$")).ToList();
            s.Equal("", string.Join(' ', hosts.Except(["www.w3.org", "schemas.microsoft.com"])), "every address in the world is on a reserved domain");

            var headers = await Headers(client, Sam);
            s.Check(headers.Count(h => h.Unread) is >= 8 and <= 30, "a believable number of messages is unread", headers.Count(h => h.Unread).ToString());
            s.Check(headers.Count(h => h.Flag is { State: FlagState.Flagged, Due: not null }) >= 4 && headers.Any(h => h.Flag is { State: FlagState.Flagged, Due: null }), "flags with and without due dates");
            s.Check(headers.Any(h => h.Importance == Importance.High) && headers.Any(h => h.Categories.Contains("Arabic")) && headers.Select(h => h.Categories).Any(c => c.Count > 0), "importance and categories are used");
            var folders = await client.FoldersAsync(Sam, default);
            s.Check(folders.Where(f => f.Name is "Newsletters" or "Admin" || f.Kind is FolderKind.Junk or FolderKind.Deleted or FolderKind.Sent).All(f => f.Total >= 2) && folders.Single(f => f.Name == "Cove Energy").ParentId == folders.Single(f => f.Name == "Clients").Id, "folders are nested and in use", string.Join(", ", folders.Select(f => $"{f.Name} {f.Total}")));
            s.Check(folders.Single(f => f.Name == "Newsletters").Total >= 4 && headers.Where(h => h.From.Address == "leen@qasim-translation.example" && !h.Subject.Contains("Invoice")).All(h => h.Categories.Contains("Arabic")), "the two rules did their work on arrival");
            s.Equal("Newsletters, Arabic from Leen", string.Join(", ", (await ((IMailRules)client).RulesAsync(Sam, default)).Select(r => r.Name)), "two rules are set up");
            var away = await ((IAutomaticReplies)client).AutomaticRepliesAsync(Sam, default);
            s.Check(away.Mode == AutoReplyMode.Off && away.InternalHtml.Length > 20 && away.ExternalHtml.Length > 20 && away.InternalHtml != away.ExternalHtml, "automatic replies are written and switched off");
            s.Check((await ((IDirectory)client).ContactsAsync(Sam, default)).Count >= 12 && (await ((IDirectory)client).FindPeopleAsync(Sam, "priya", 5, default)).Any(p => p.Address.Address == "priya.raman@northline.example"), "contacts and colleagues can be found");

            var calendar = (ICalendar)client;
            var monday = new DateTimeOffset(2026, 10, 12, 0, 0, 0, TimeSpan.FromHours(4));
            IReadOnlyList<CalendarEvent>[] weeks = [await calendar.EventsAsync(Sam, monday, monday.AddDays(7), default), await calendar.EventsAsync(Sam, monday.AddDays(7), monday.AddDays(14), default)];
            s.Metric("Events this week and next", $"{weeks[0].Count} and {weeks[1].Count}");
            s.Check(weeks.All(w => w.Count >= 5), "this week and next are both busy");
            s.Equal("14:00 15:00", string.Join(' ', weeks.Select(w => w.Single(e => e.Title == "Cove Energy | Weekly design call").Start.ToString("HH:mm"))), "next week's design call is an hour later than usual");
            var call = weeks[1].Single(e => e.Title == "Tarn Water | Site call");
            s.Check(call.TimeZone == "Europe/London" && call.Start == new DateTimeOffset(2026, 10, 21, 10, 0, 0, TimeSpan.FromHours(1)) && call.MyResponse == ResponseStatus.Tentative, "the London call is in London time and tentative");
            s.Equal(ResponseStatus.NotResponded, weeks[1].Single(e => e.Title.EndsWith("Sign-off meeting")).MyResponse, "one invitation is waiting for an answer");
            s.Check(weeks[0].Any(e => e.Cancelled) && weeks.SelectMany(w => w).Any(e => e.AllDay) && weeks.SelectMany(w => w).Any(e => e.Private), "cancelled, all-day and private events are there");
            var kinds = headers.Select(h => h.Kind).ToHashSet();
            s.Check(new[] { ItemKind.MeetingRequest, ItemKind.MeetingCancelled, ItemKind.MeetingResponse, ItemKind.DeliveryReport }.All(kinds.Contains), "meeting messages of every kind are in the mailbox", string.Join(' ', kinds));
            s.Check(mail.Any(l => l.Mime.BodyParts.OfType<TextPart>().Any(p => p.ContentType.Parameters["method"] == "COUNTER")), "somebody proposed a new time");
        }
        finally { world.Dispose(); }

        // Opening it again changes nothing, even when asked for more.
        clock.Advance(TimeSpan.FromHours(1));
        using var again = await PracticeWorld.CreateAsync(folder, clock, 500);
        using var before = await PracticeWorld.CreateAsync(folder, clock);
        s.Equal(before.Inspect(Sam).Count, again.Inspect(Sam).Count, "opening an existing world adds nothing");
        s.Check(again.Inspect(Sam).Count < 320, "bulk mail isn't added to an existing world");
    }

    /// <summary>Opens the file the way its own application would begin to.</summary>
    static bool Sound(string name, byte[] data)
    {
        try
        {
            switch (Path.GetExtension(name).ToLowerInvariant())
            {
                case ".pdf":
                    var text = Encoding.Latin1.GetString(data);
                    int table = int.Parse(Regex.Match(text, @"startxref\s+(\d+)\s+%%EOF\s*$").Groups[1].Value);
                    var entries = Regex.Matches(text[table..], @"(\d{10}) 00000 n");
                    return text.StartsWith("%PDF-") && text[table..].StartsWith("xref") && entries.Count > 3 && entries.Select((e, i) => text[int.Parse(e.Groups[1].Value)..].StartsWith($"{i + 1} 0 obj")).All(x => x);
                case ".docx" or ".xlsx":
                    using (var zip = new ZipArchive(new MemoryStream(data)))
                    {
                        foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".xml") || e.Name.EndsWith(".rels"))) using (var stream = entry.Open()) XDocument.Load(stream);
                        return zip.GetEntry("[Content_Types].xml") != null && zip.GetEntry(name.EndsWith(".docx") ? "word/document.xml" : "xl/workbook.xml") != null;
                    }
                case ".png":
                    var frame = BitmapFrame.Create(new MemoryStream(data), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    return frame.PixelWidth > 1 && frame.PixelHeight > 1;
                default: return data.Length > 0;
            }
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or System.Xml.XmlException or NotSupportedException or IOException or ArgumentException) { return false; }
    }

    static async Task<List<MessageHeader>> Headers(IMailProvider client, string account)
    {
        List<MessageHeader> all = [];
        await foreach (var page in client.SyncAsync(account, null, default)) all.AddRange(page.Upserts);
        return all;
    }

    /// <summary>The world is built around today, so it has to work on any day: weekends, midnight, clock changes and the leap day.</summary>
    static async Task AnyDay(Suite s)
    {
        DateTimeOffset[] days = [new(2026, 10, 17, 20, 30, 0, TimeSpan.Zero), new(2026, 10, 18, 0, 5, 0, TimeSpan.Zero), new(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), new(2028, 2, 29, 12, 0, 0, TimeSpan.Zero), new(2027, 1, 1, 4, 0, 0, TimeSpan.Zero)];
        List<string> wrong = [];
        for (int i = 0; i < days.Length; i++)
        {
            using var world = await PracticeWorld.CreateAsync(s.Folder("practice-day-" + i), new LabClock(days[i]));
            var items = Owner.SelectMany(world.Inspect).ToList();
            if (items.Count < 240 || items.Any(m => m.Received > days[i]) || items.Any(m => m.Folder.Kind == FolderKind.Outbox)) wrong.Add(days[i].ToString("u"));
        }
        s.Equal("", string.Join(", ", wrong), "the world can be built on a weekend, at midnight, on a clock change, on a leap day and at new year");
    }

    static async Task Load(Suite s)
    {
        const int Count = 12_000;
        var watch = Stopwatch.StartNew();
        using var world = await PracticeWorld.CreateAsync(s.Folder("practice-bulk"), new LabClock(Now), Count);
        var time = watch.Elapsed;
        s.Metric("Building the world with 12,000 more messages", $"{time.TotalSeconds:N1} s");
        s.Check(time < TimeSpan.FromSeconds(60), "12,000 messages are generated in under a minute", $"{time.TotalSeconds:N1} s");
        await using var client = world.Connect();
        watch.Restart();
        var headers = await Headers(client, Sam);
        s.Metric("First download of all headers", $"{headers.Count} in {watch.ElapsedMilliseconds} ms");
        var bulk = headers.Where(h => h.InternetMessageId.StartsWith("bulk.")).ToList();
        s.Equal(Count, bulk.Count, "every generated message can be downloaded");
        s.Check(bulk.Select(h => h.Subject.Replace("Re: ", "")).Distinct().Count() is > 200 and < 900, "they have several hundred subjects", bulk.Select(h => h.Subject.Replace("Re: ", "")).Distinct().Count().ToString());
        s.Check(bulk.GroupBy(h => h.ConversationId).Max(g => g.Count()) is > 120 and < 400, "one generated chain has over 120 messages", bulk.GroupBy(h => h.ConversationId).Max(g => g.Count()).ToString());
        s.Check(bulk.All(h => h.Received < Now.AddDays(-120)) && bulk.Count(h => h.Outgoing) > 1000 && bulk.Count(h => h.Subject.Any(c => c is > '\u0600' and < '\u0700')) > 500, "they're older than the written mail and include sent and Arabic ones");
        using var second = await PracticeWorld.CreateAsync(s.Folder("practice-same-a"), new LabClock(Now), 400);
        using var third = await PracticeWorld.CreateAsync(s.Folder("practice-same-b"), new LabClock(Now), 400);
        static string Print(ControlledService w) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData([.. w.Inspect(Sam).Where(i => Encoding.ASCII.GetString(i.Mime, 0, Math.Min(900, i.Mime.Length)).Contains("<bulk.")).SelectMany(i => i.Mime)]));
        s.Equal(Print(second), Print(third), "generated mail is the same every time");
    }
}
