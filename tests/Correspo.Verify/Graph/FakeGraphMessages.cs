using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MimeKit;

namespace Correspo.Verify.GraphMail;

/// <summary>One message as the mailbox keeps it.</summary>
sealed class Item
{
    public required string Lasting, Id, Folder;
    public required byte[] Mime;
    public JsonObject Fields = [];
    /// <summary>Extended properties by the names they were set with.</summary>
    public readonly Dictionary<string, string> Extra = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<JsonObject> Files = [];
    /// <summary>Files that were added after the message was made.</summary>
    public readonly List<JsonObject> Added = [];
    /// <summary>When it shows up, and whether it still has to.</summary>
    public DateTimeOffset From;
    public bool Late;
    /// <summary>When a message that was sent for later goes out.</summary>
    public DateTimeOffset? Due;
    /// <summary>When the service touches it again by itself, and how often it has.</summary>
    public readonly List<DateTimeOffset> Stirs = [];
    public int Turn;
    public bool Draft => (bool)Fields["isDraft"]!;
    public bool Read => (bool)Fields["isRead"]!;
    public string Subject => (string)Fields["subject"]!;
}

/// <summary>One message that left for its recipients.</summary>
sealed record Delivery(string Token, string From, string[] To, string[] Cc, string[] Bcc, Item Copy, bool Receipt)
{
    public string[] Everybody => [.. To.Concat(Cc).Concat(Bcc).Order()];
}

sealed partial class FakeGraph
{
    public readonly List<Item> Items = [];
    public readonly List<Delivery> Deliveries = [];
    /// <summary>Receipts Exchange sent by itself because a message that asked for one was read or thrown away.</summary>
    public int OwnReceipts;
    /// <summary>MIME that named a hidden recipient.</summary>
    public int BccInMime;
    /// <summary>How long a sent copy, and a new draft, take to show up.</summary>
    public TimeSpan SentDelay, DraftDelay;
    /// <summary>A deleted message goes to Deleted Items first, and only from there for good. The documentation leaves this open.</summary>
    public bool DeleteToBin;
    /// <summary>Whether a message id set on a draft stays when it is sent.</summary>
    public bool KeepsMessageId = true;
    /// <summary>Draws the line for people this account may not send for.</summary>
    public Func<string, bool> MaySendAs = _ => true;
    /// <summary>Where a message waits for its time isn't documented: among the drafts and still called one, or in the Outbox and no longer a draft.</summary>
    public bool WaitsInOutbox;
    /// <summary>Whoever is due goes out, whether or not anybody asks.</summary>
    void Leave()
    {
        foreach (var i in Items.Where(i => i.Due <= clock.GetUtcNow()).ToArray())
        {
            var due = i.Due!.Value; i.Due = null;
            if (i.Folder is "deleteditems" or Recoverable) continue;
            Deliver(i, due);
        }
    }
    /// <summary>
    /// How long after a draft was made, changed or given a file the service touches it again by itself: a new change key, the same words in other HTML, other sizes for its files, and it is reported as changed.
    /// People, subject, words and file names stay. Nothing by default, which is calmer than any real service.
    /// </summary>
    public TimeSpan[] Restless = [];
    /// <summary>That a draft has files is known at once in the list of its files, and in the draft itself only when the service has touched it again. Not proven of the real one.</summary>
    public bool LateFiles;
    /// <summary>How often the service touched a draft by itself.</summary>
    public int Stirred;
    /// <summary>The time of the last change, whoever made it. The service has only this one, so a draft it touched by itself looks newer.</summary>
    void Edited(Item i) => i.Fields["lastModifiedDateTime"] = Stamp(clock.GetUtcNow());
    void Unsettle(Item i) { if (i.Draft) foreach (var after in Restless) i.Stirs.Add(clock.GetUtcNow() + after); }
    void Stir()
    {
        foreach (var i in Items.Where(i => i.Stirs.Count > 0).ToArray())
        {
            if (i.Stirs.RemoveAll(at => at <= clock.GetUtcNow()) == 0 || !i.Draft || i.Folder != "drafts") continue;
            i.Turn++; Stirred++; if (MimeMessage.Load(new MemoryStream(i.Mime)).HtmlBody is { } html) Reword(i, null, Restyled(html, i.Turn), true);
            foreach (var f in i.Files) f["size"] = Convert.FromBase64String((string)f["contentBytes"]!).Length + 90 + i.Turn % 5 * 7;
            i.Fields["hasAttachments"] = i.Files.Any(f => !(bool)f["isInline"]!); i.Fields["changeKey"] = NewId("K"); Edited(i); Note(i, i.Folder);
        }
    }
    /// <summary>The same words as another program writes them: a note of its own in the head, a frame around the text, other quotes, letters as numbers, line breaks between the paragraphs.</summary>
    static string Restyled(string html, int turn)
    {
        html = Regex.Replace(html, "<meta name=\"?'?servicepass[^>]*>", ""); if (!html.Contains("<html", StringComparison.OrdinalIgnoreCase)) html = $"<html><head></head><body>{html}</body></html>";
        if (!html.Contains("<head", StringComparison.OrdinalIgnoreCase)) html = Regex.Replace(html, "<html[^>]*>", m => m.Value + "<head></head>", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "</head>", $"<meta name=\"servicepass\" content=\"{turn}\"></head>", RegexOptions.IgnoreCase);
        int at = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase); at = at < 0 ? 0 : html.IndexOf('>', at) + 1; string head = html[..at], body = html[at..];
        if (!body.Contains("service-frame")) { int end = body.LastIndexOf("</body", StringComparison.OrdinalIgnoreCase); if (end < 0) end = body.Length; body = "<div class=\"service-frame\">" + body[..end] + "</div>" + body[end..]; }
        if (turn % 2 == 1)
        {
            body = Regex.Replace(body, "<[a-zA-Z][^>]*>", m => Regex.Replace(m.Value, "=\"([^\"']*)\"", "='$1'"));
            body = string.Concat(body.Select(c => c > 127 && !char.IsSurrogate(c) ? $"&#{(int)c};" : c.ToString())); body = Regex.Replace(body, "</(p|div|li|tr|table|ul|ol|blockquote)>(?!\r)", "$0\r\n", RegexOptions.IgnoreCase);
        }
        else
        {
            body = Regex.Replace(body, "<[a-zA-Z][^>]*>", m => Regex.Replace(m.Value, "='([^\"']*)'", "=\"$1\""));
            body = Regex.Replace(body, "&#(\\d+);", m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is > 127 and < 0xD800 and var c ? ((char)c).ToString() : m.Value); body = Regex.Replace(body, ">\\r\\n", ">");
        }
        return head + body;
    }
    /// <summary>Recipients the service leaves out without a word.</summary>
    public Func<string, bool> Omits = _ => false;
    readonly Dictionary<string, (Item Item, JsonObject File, List<byte> Bytes)> uploads = [];

    string NewId(string kind) => $"{kind}AAMkAGI2/{Interlocked.Increment(ref last)}+x==";
    bool Visible(Item i) => i.From <= clock.GetUtcNow();
    void Delay(Item i, TimeSpan by) => (i.From, i.Late) = (clock.GetUtcNow() + by, by > TimeSpan.Zero);
    bool Hidden(Item i) => i.Folder == Recoverable;
    public Item[] In(string folder) { lock (gate) { Leave(); Stir(); return [.. Items.Where(i => i.Folder == folder && Visible(i))]; } }
    static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    static JsonObject Person(MailboxAddress p) => new() { ["emailAddress"] = new JsonObject { ["name"] = p.Name ?? "", ["address"] = p.Address } };
    static JsonArray People(InternetAddressList list) => new([.. list.Mailboxes.Select(p => (JsonNode)Person(p))]);
    static string[] Addresses(JsonNode? list) => [.. (list?.AsArray() ?? []).Select(p => (string)p!["emailAddress"]!["address"]!)];

    /// <summary>Makes a message from MIME, with every field the service derives from it.</summary>
    Item Make(byte[] mime, string folder, bool draft, DateTimeOffset received)
    {
        var message = MimeMessage.Load(new MemoryStream(mime));
        string lasting = NewId("L");
        var item = new Item { Lasting = lasting, Id = NewId("C"), Folder = folder, Mime = mime };
        foreach (var part in message.BodyParts.OfType<MimePart>().Where(p => p.IsAttachment || p is not TextPart))
        {
            var bytes = new MemoryStream();
            part.Content?.DecodeTo(bytes);
            item.Files.Add(new() { ["@odata.type"] = "#microsoft.graph.fileAttachment", ["id"] = NewId("F"), ["name"] = part.FileName ?? "", ["contentType"] = part.ContentType.MimeType, ["size"] = bytes.Length, ["isInline"] = !part.IsAttachment && part.ContentId != null, ["contentId"] = part.ContentId, ["contentBytes"] = Convert.ToBase64String(bytes.ToArray()) });
        }
        var text = Regex.Replace(message.TextBody ?? Regex.Replace(message.HtmlBody ?? "", "<[^>]*>", " "), @"[^\S\n]+", " ").Trim();
        item.Fields = new()
        {
            ["changeKey"] = NewId("K"), ["subject"] = message.Subject ?? "", ["bodyPreview"] = text.Length > 255 ? text[..255] : text, ["from"] = message.From.Mailboxes.FirstOrDefault() is { } from ? Person(from) : null,
            ["sender"] = (message.Sender ?? message.From.Mailboxes.FirstOrDefault()) is { } sender ? Person(sender) : null, ["toRecipients"] = People(message.To), ["ccRecipients"] = People(message.Cc), ["bccRecipients"] = People(message.Bcc),
            ["replyTo"] = People(message.ReplyTo), ["receivedDateTime"] = Stamp(received), ["sentDateTime"] = Stamp(message.Date == default ? received : message.Date), ["createdDateTime"] = Stamp(received), ["lastModifiedDateTime"] = Stamp(clock.GetUtcNow()),
            ["isRead"] = draft, ["isDraft"] = draft, ["importance"] = message.Importance switch { MessageImportance.High => "high", MessageImportance.Low => "low", _ => "normal" }, ["categories"] = new JsonArray(),
            ["flag"] = new JsonObject { ["flagStatus"] = "notFlagged" }, ["hasAttachments"] = item.Files.Any(f => !(bool)f["isInline"]!), ["internetMessageId"] = message.MessageId == null ? $"<{lasting}@service.example>" : $"<{message.MessageId}>",
            ["conversationId"] = "conv-" + (message.Subject ?? "").Replace("Re: ", ""), ["isReadReceiptRequested"] = !draft && message.Headers.Contains(HeaderId.DispositionNotificationTo), ["isDeliveryReceiptRequested"] = false
        };
        item.Extra["String 0x001A"] = "IPM.Note";
        item.Extra["Integer 0x0E08"] = mime.Length.ToString(CultureInfo.InvariantCulture);
        if (message.InReplyTo != null) item.Extra["String 0x1042"] = $"<{message.InReplyTo}>";
        if (message.References.Count > 0) item.Extra["String 0x1039"] = string.Join(' ', message.References.Select(r => $"<{r}>"));
        if (!draft) item.Extra["String 0x0040"] = "Mira Haddad";
        return item;
    }

    /// <summary>Brings a message into the mailbox, as if it had arrived.</summary>
    public Item Put(byte[] mime, string folder = "inbox", DateTimeOffset? received = null, bool draft = false, Action<Item>? with = null)
    {
        lock (gate)
        {
            var item = Make(mime, folder, draft, received ?? clock.GetUtcNow());
            with?.Invoke(item);
            Items.Add(item);
            Note(item, folder); Unsettle(item);
            return item;
        }
    }

    /// <summary>Does something to a message as another program would.</summary>
    public void Touch(Item item, Action<Item> change) { lock (gate) { change(item); item.Fields["changeKey"] = NewId("K"); Note(item, item.Folder); } }
    public void Shift(Item item, string folder)
    {
        lock (gate)
        {
            var from = item.Folder;
            // Only lasting ids survive this.
            (item.Folder, item.Id) = (folder, NewId("C"));
            Note(item, from);
            Note(item, folder);
        }
    }
    public void Destroy(Item item) { lock (gate) { Items.Remove(item); Note(item, item.Folder); } }
    /// <summary>Another device sends a draft. It is the same item from then on, in Sent Items and no draft any more, and keeps its lasting id. That is documented for a draft sent through Graph, and not proven of a phone.</summary>
    /// <param name="anew">The harder case: the draft goes for good, and what lies in Sent Items is another item with the same message id.</param>
    public Item Dispatch(Item item, bool anew = false)
    {
        lock (gate)
        {
            if (!item.Draft || item.Due != null) throw new InvalidOperationException("Only a draft can be sent from another device.");
            var going = item;
            if (anew)
            {
                going = Make(item.Mime, "drafts", true, clock.GetUtcNow()); going.Fields = (JsonObject)item.Fields.DeepClone(); going.Files.Clear(); going.Files.AddRange(item.Files); going.Added.AddRange(item.Added); foreach (var (name, value) in item.Extra) going.Extra[name] = value;
                Items.Remove(item); Note(item, item.Folder); Items.Add(going);
            }
            Deliver(going, clock.GetUtcNow()); going.Fields["changeKey"] = NewId("K"); return going;
        }
    }

    /// <summary>Messages whose recall was requested. How it goes is told only in a mail, long afterwards.</summary>
    public readonly List<string> Recalled = [];
    /// <summary>What a mailbox answers that doesn't know the request, or doesn't allow it.</summary>
    public (int Status, string Code, string Words)? NoRecall;
    Answer Recall(Asked a, string id)
    {
        if (a.Method != "POST" || a.Body != null) return Refuse(400, "BadRequest");
        if (NoRecall is { } no) return new(no.Status, new JsonObject { ["error"] = new JsonObject { ["code"] = no.Code, ["message"] = no.Words } });
        if (Find(id) is not { Draft: false, Folder: "sentitems" } item) return Refuse(400, "ErrorInvalidIdMalformed");
        Recalled.Add(item.Lasting); return new(202, Raw: "{ \"Successfully submitted recall request.\" }"u8.ToArray());
    }

    Item? Find(string id) => Items.FirstOrDefault(i => (i.Lasting == id || i.Id == id) && Visible(i));

    /// <summary>The bytes of one file by itself.</summary>
    Answer File(string id, string file) => Find(id)?.Files.FirstOrDefault(f => (string)f["id"]! == file) is { } found ? new(200, Raw: Convert.FromBase64String((string)found["contentBytes"]!)) : Missing();

    Answer Message(Asked a, string id, string rest, Dictionary<string, string> query, bool lasting)
    {
        if (Find(id) is not { } item) return Missing();
        switch (a.Method, rest)
        {
            case ("GET", ""): return Selected(query) is { } wrong ? wrong : Ok(Show(item, query, lasting));
            case ("GET", "/$value"): return new(200, Raw: Whole(item));
            case ("GET", "/attachments") when query.GetValueOrDefault("$select")?.Contains(FileCast) == true && !FileCasts: return Refuse(400, "BadRequest");
            case ("GET", "/attachments"): return Ok(new JsonObject { ["value"] = new JsonArray([.. item.Files.Select(f => { var shown = (JsonObject)f.DeepClone(); if (query.GetValueOrDefault("$select") is { } fields) foreach (var name in shown.Select(p => p.Key).Except(fields.Split(',').Select(f => f[(f.LastIndexOf('/') + 1)..]).Append("@odata.type")).ToArray()) shown.Remove(name); return (JsonNode)shown; })]) });
            case ("PATCH", ""): return Change(item, a.Body!.AsObject()) ?? Ok(Show(item, query, lasting));
            case ("DELETE", ""): return Delete(item);
            case ("POST", "/move"):
                if (Named((string)a.Body!["destinationId"]!) is not { } target) return Refuse(404, "ErrorItemNotFound");
                if (target.Id == item.Folder) return Refuse(400, "ErrorMoveCopyFailed");
                Shift(item, target.Id);
                return Ok(Show(item, query, lasting), 201);
            case ("POST", "/copy"):
                if (Named((string)a.Body!["destinationId"]!) is not { } place) return Refuse(404, "ErrorItemNotFound");
                var copy = Make(item.Mime, place.Id, item.Draft, DateTimeOffset.Parse((string)item.Fields["receivedDateTime"]!, CultureInfo.InvariantCulture));
                copy.Fields = (JsonObject)item.Fields.DeepClone();
                Items.Add(copy);
                Note(copy, place.Id);
                return Ok(Show(copy, query, lasting), 201);
            case ("POST", "/send"): return Send(item);
            case ("POST", "/attachments"): return Attach(item, a.Body!.AsObject());
            case ("POST", "/attachments/createUploadSession"):
                var file = a.Body!["AttachmentItem"]!.AsObject();
                if ((int)file["size"]! < 3 << 20) return Refuse(400, "ErrorAttachmentSizeShouldNotBeLessThanMinimumSize");
                var key = Guid.NewGuid().ToString("N");
                uploads[key] = (item, (JsonObject)file.DeepClone(), []);
                return Ok(new JsonObject { ["uploadUrl"] = $"https://{UploadHost}/{key}?authtoken=practice", ["nextExpectedRanges"] = new JsonArray("0-") }, 201);
        }
        return Refuse(400, "BadRequest");
    }

    /// <summary>Some fields exist only on some kinds of message. Asking for one without naming its kind is an error, and a service that knows no such question refuses it altogether.</summary>
    Answer? Selected(Dictionary<string, string> query) => query.GetValueOrDefault("$select")?.Split(',').Any(f => f.EndsWith("meetingMessageType") && (!Casts || f != Cast)) == true ? Refuse(400, "BadRequest") : null;
    const string Cast = "microsoft.graph.eventMessage/meetingMessageType", FileCast = "microsoft.graph.fileAttachment/contentId";
    /// <summary>Whether what only files have can be asked for among attachments of every kind.</summary>
    public bool FileCasts = true;
    /// <summary>Whether a field that only meeting messages have can be asked for under the name of their type.</summary>
    public bool Casts = true;
    /// <summary>The service may list fewer messages at a time than it was asked for.</summary>
    public int MostListed = 1000;
    /// <summary>The service writes the number of a property without the zeros it was asked with.</summary>
    static string Spelled(string name) => Regex.Replace(name, "0x0*([0-9A-Fa-f]+)", m => "0x" + m.Groups[1].Value.ToLowerInvariant());

    JsonObject Show(Item item, Dictionary<string, string> query, bool lasting)
    {
        var shown = new JsonObject();
        if (item.Fields["@odata.type"] is { } type) shown["@odata.type"] = type.DeepClone();
        shown["id"] = lasting ? item.Lasting : item.Id;
        var fields = query.GetValueOrDefault("$select")?.Split(',');
        foreach (var (name, value) in item.Fields) if (name != "@odata.type" && (fields == null || fields.Contains(name) || name == "meetingMessageType" && fields.Contains(Cast))) shown[name] = value?.DeepClone();
        if (fields == null || fields.Contains("parentFolderId")) shown["parentFolderId"] = item.Folder;
        if (fields?.Contains("internetMessageHeaders") == true) shown["internetMessageHeaders"] = new JsonArray([.. MimeMessage.Load(new MemoryStream(item.Mime)).Headers.Select(h => (JsonNode)new JsonObject { ["name"] = h.Field, ["value"] = h.Value })]);
        if (fields?.Contains("body") == true)
        {
            var message = MimeMessage.Load(new MemoryStream(item.Mime)); shown["body"] = new JsonObject { ["contentType"] = "html", ["content"] = message.HtmlBody ?? "<html><head><!-- converted from text --></head><body><div class=\"PlainText\">" + System.Net.WebUtility.HtmlEncode(message.TextBody ?? "") + "</div></body></html>" };
        }
        if (query.GetValueOrDefault("$expand") is { } expand)
            shown["singleValueExtendedProperties"] = new JsonArray([.. Regex.Matches(expand, "id eq '([^']+)'").Select(m => m.Groups[1].Value).Where(item.Extra.ContainsKey).Select(n => (JsonNode)new JsonObject { ["id"] = Spelled(n), ["value"] = item.Extra[n] })]);
        return shown;
    }

    /// <param name="path">Where the rest can be asked for. Without it the service leaves out that there is more.</param>
    Answer List(IEnumerable<Item> items, Dictionary<string, string> query, bool lasting, string? path = null)
    {
        if (Selected(query) is { } wrong) return wrong;
        if (query.GetValueOrDefault("$filter") is { } filter)
        {
            if (Regex.Match(filter, @"^singleValueExtendedProperties/Any\(ep: ep/id eq '([^']+)' and ep/value eq '([^']+)'\)$") is { Success: true } mark) items = items.Where(i => i.Extra.GetValueOrDefault(mark.Groups[1].Value) == mark.Groups[2].Value);
            else if (Regex.IsMatch(filter, @"^internetMessageId eq '[^']*'( or internetMessageId eq '[^']*')*$")) { var names = Regex.Matches(filter, "'([^']*)'").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase); items = items.Where(i => names.Contains((string)i.Fields["internetMessageId"]!)); }
            else return Refuse(400, "ErrorInvalidUrlQueryFilter");
        }
        int top = Math.Min(MostListed, int.Parse(query.GetValueOrDefault("$top") ?? "10", CultureInfo.InvariantCulture)), skip = int.Parse(query.GetValueOrDefault("$skip") ?? "0", CultureInfo.InvariantCulture);
        var all = items.ToArray();
        var page = new JsonObject { ["value"] = new JsonArray([.. all.Skip(skip).Take(top).Select(i => (JsonNode)Show(i, query, lasting))]) };
        if (path != null && all.Length > skip + top) page["@odata.nextLink"] = $"https://graph.microsoft.com/v1.0/{path}?" + string.Join('&', query.Where(q => q.Key != "$skip").Append(new("$skip", (skip + top).ToString(CultureInfo.InvariantCulture))).Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}"));
        return Ok(page);
    }

    Answer Import(Asked a, bool lasting)
    {
        if (a.Text.Length > 4 << 20) return Refuse(413, "ErrorMessageSizeExceeded");
        var mime = Convert.FromBase64String(a.Text);
        if (MimeMessage.Load(new MemoryStream(mime)).Headers.Any(h => hop.Contains(h.Field, StringComparer.OrdinalIgnoreCase))) BccInMime++;
        var item = Make(mime, "drafts", true, clock.GetUtcNow());
        // A draft belongs to whoever is signed in, whatever its From line says. The documentation doesn't say, so the harder case is taken.
        foreach (var name in (string[])["from", "sender"]) item.Fields[name] = Person(new MailboxAddress(World.Mira.Name, World.Mira.Address));
        Delay(item, DraftDelay);
        Items.Add(item);
        Note(item, "drafts"); Unsettle(item);
        return Ok(Show(item, [], lasting), 201);
    }

    /// <summary>What the service refuses to change in a message that isn't a draft, as it announced for the end of 2026. Nothing of a refused change is done.</summary>
    public string[] Guarded = [];
    /// <summary>How it says so. The announcement doesn't tell.</summary>
    public (int Status, string Code) Guard = (403, "ErrorAccessDenied");
    Answer? Change(Item item, JsonObject set)
    {
        if (!item.Draft && set.Any(p => Guarded.Contains(p.Key))) return Refuse(Guard.Status, Guard.Code);
        string[] always = ["isRead", "flag", "categories", "importance", "isReadReceiptRequested", "singleValueExtendedProperties"], draft = ["toRecipients", "ccRecipients", "bccRecipients", "from", "internetMessageId", "isDeliveryReceiptRequested", "subject", "body"];
        if (set.Any(p => !always.Contains(p.Key) && !(item.Draft && draft.Contains(p.Key)))) return Refuse(400, "ErrorInvalidPropertySet");
        if (set["flag"] is JsonObject flag && flag["dueDateTime"] != null && flag["startDateTime"] == null) return Refuse(400, "ErrorInvalidArgument");
        bool onlyRead = set.Count == 1 && set.ContainsKey("isRead"), before = item.Read;
        foreach (var (name, value) in set)
            if (name == "body") Reword(item, null, (string)value!["content"]!, (string)value["contentType"]! == "html");
            else if (name == "singleValueExtendedProperties") foreach (var p in value!.AsArray()) item.Extra[(string)p!["id"]!] = (string)p["value"]!;
            // Parts of a flag that aren't named keep their value, as they do in the service. Only no flag at all clears its dates.
            else if (name == "flag") { var old = item.Fields["flag"]!.AsObject(); if ((string)value!["flagStatus"]! == "notFlagged") item.Fields["flag"] = value.DeepClone(); else foreach (var (part, given) in value.AsObject()) old[part] = given?.DeepClone(); }
            else item.Fields[name] = name.EndsWith("Recipients") ? new JsonArray([.. value!.AsArray().Where(p => !Omits((string)p!["emailAddress"]!["address"]!)).Select(p => p!.DeepClone())]) : value?.DeepClone();
        if (!before && item.Read && !item.Draft && (bool)item.Fields["isReadReceiptRequested"]!) OwnReceipts++;
        if (set.ContainsKey("subject")) Reword(item, item.Subject, null, false);
        item.Fields["changeKey"] = NewId("K"); if (!onlyRead) { Edited(item); Unsettle(item); }
        Note(item, item.Folder, onlyRead);
        return null;
    }
    /// <summary>Writes a draft anew. Its files stay as they are.</summary>
    void Reword(Item item, string? subject, string? words, bool html)
    {
        var message = MimeMessage.Load(new MemoryStream(item.Mime)); if (subject != null) message.Subject = subject;
        if (words != null)
        {
            var part = message.BodyParts.OfType<TextPart>().First(p => !p.IsAttachment && (p.IsHtml || message.HtmlBody == null)); var next = new TextPart(html ? "html" : "plain") { Text = words };
            message.Body = Swap(message.Body!);
            // A part that says the same in other words goes with it.
            MimeEntity Swap(MimeEntity at)
            {
                if (at == part) return next; if (at is not Multipart many) return at;
                for (int i = 0; i < many.Count; i++) { var was = many[i]; if (Swap(was) is var now && now != was) { if (many is MultipartAlternative) return now; many[i] = now; break; } }
                return many;
            }
            string plain = Regex.Replace(Regex.Replace(words, "<[^>]*>", " "), @"\s+", " ").Trim(); item.Fields["bodyPreview"] = plain.Length > 255 ? plain[..255] : plain;
        }
        item.Mime = World.Bytes(message); if (subject != null) item.Fields["subject"] = subject;
    }
    /// <summary>Another device writes something else into a draft.</summary>
    public void Rewrite(Item item, string subject, string html) { lock (gate) { Reword(item, subject, html, true); item.Fields["changeKey"] = NewId("K"); Edited(item); Unsettle(item); Note(item, item.Folder); } }

    /// <summary>Another device puts another file in the place of one, under the same name. It is a new file with an id of its own.</summary>
    public void Swap(Item item, string name, byte[] bytes)
    {
        lock (gate)
        {
            var old = item.Files.Single(f => (string)f["name"]! == name); var next = (JsonObject)old.DeepClone(); next["id"] = NewId("F"); next["size"] = bytes.Length; next["contentBytes"] = Convert.ToBase64String(bytes);
            item.Files[item.Files.IndexOf(old)] = next; if (item.Added.IndexOf(old) is >= 0 and var at) item.Added[at] = next;
            else { var message = MimeMessage.Load(new MemoryStream(item.Mime)); message.Attachments.OfType<MimePart>().Single(p => p.FileName == name).Content = new MimeContent(new MemoryStream(bytes)); item.Mime = World.Bytes(message); }
            item.Fields["changeKey"] = NewId("K"); Edited(item); Unsettle(item); Note(item, item.Folder);
        }
    }
    /// <summary>The bytes of a file as they lie in the mailbox.</summary>
    public byte[] Bytes(Item item, string name) { lock (gate) return Convert.FromBase64String((string)item.Files.Single(f => (string)f["name"]! == name)["contentBytes"]!); }

    Answer Delete(Item item)
    {
        if (Hidden(item)) return Refuse(403, "ErrorAccessDenied");
        if (!item.Read && !item.Draft && (bool)item.Fields["isReadReceiptRequested"]!) { OwnReceipts++; item.Fields["isReadReceiptRequested"] = false; }
        Shift(item, DeleteToBin && item.Folder != "deleteditems" ? "deleteditems" : Recoverable);
        return new(204);
    }

    Answer Attach(Item item, JsonObject file)
    {
        var bytes = Convert.FromBase64String((string)file["contentBytes"]!);
        if (bytes.Length >= 3 << 20) return Refuse(413, "ErrorMessageSizeExceeded");
        return Keep(item, file, bytes);
    }
    Answer Keep(Item item, JsonObject given, byte[] bytes)
    {
        var file = new JsonObject { ["@odata.type"] = "#microsoft.graph.fileAttachment", ["id"] = NewId("F"), ["name"] = (string?)given["name"], ["contentType"] = (string?)given["contentType"], ["size"] = bytes.Length, ["isInline"] = (bool?)given["isInline"] ?? false, ["contentId"] = (string?)given["contentId"], ["contentBytes"] = Convert.ToBase64String(bytes) };
        item.Files.Add(file);
        item.Added.Add(file);
        if (!LateFiles) item.Fields["hasAttachments"] = item.Files.Any(f => !(bool)f["isInline"]!);
        Edited(item); Unsettle(item); Note(item, item.Folder);
        return Ok(new JsonObject { ["id"] = (string)file["id"]!, ["name"] = (string)file["name"]! }, 201);
    }

    Answer Upload(Asked a, byte[] bytes)
    {
        if (!uploads.TryGetValue(a.Path["upload/".Length..], out var session) || a.Method != "PUT") return Missing();
        var range = Regex.Match(a.Range, @"^bytes (\d+)-(\d+)/(\d+)$");
        int size = (int)session.File["size"]!;
        if (!range.Success || bytes.Length >= 4 << 20 || int.Parse(range.Groups[1].Value) != session.Bytes.Count || int.Parse(range.Groups[2].Value) != session.Bytes.Count + bytes.Length - 1 || int.Parse(range.Groups[3].Value) != size) return Refuse(416, "InvalidRange");
        session.Bytes.AddRange(bytes);
        if (session.Bytes.Count < size) return Ok(new JsonObject { ["nextExpectedRanges"] = new JsonArray(session.Bytes.Count + "-") });
        uploads.Remove(a.Path["upload/".Length..]);
        return Find(session.Item.Lasting) == null ? Missing() : Keep(session.Item, session.File, [.. session.Bytes]);
    }

    Answer Send(Item item)
    {
        // Refused here, but the real service may be slower to notice, and then the message goes out twice.
        if (!item.Draft || item.Due != null) Offences.Add("A message that had gone was told to go again");
        if (!item.Draft || item.Due != null || Hidden(item)) return Refuse(400, "ErrorItemNotDraft");
        string from = (string)item.Fields["from"]!["emailAddress"]!["address"]!;
        string[] to = Addresses(item.Fields["toRecipients"]), cc = Addresses(item.Fields["ccRecipients"]), bcc = Addresses(item.Fields["bccRecipients"]);
        if (to.Length + cc.Length + bcc.Length == 0) return Refuse(400, "ErrorInvalidRecipients");
        if (!MaySendAs(from)) return Refuse(403, "ErrorSendAsDenied");
        if (item.Extra.GetValueOrDefault("SystemTime 0x3FEF") is { } later && DateTimeOffset.Parse(later, CultureInfo.InvariantCulture) is var due && due > clock.GetUtcNow())
        {
            item.Due = due; if (WaitsInOutbox) { item.Fields["isDraft"] = false; Shift(item, "outbox"); }
            return new(202);
        }
        Deliver(item, clock.GetUtcNow()); return new(202);
    }
    void Deliver(Item item, DateTimeOffset at)
    {
        string from = (string)item.Fields["from"]!["emailAddress"]!["address"]!;
        string[] to = Addresses(item.Fields["toRecipients"]), cc = Addresses(item.Fields["ccRecipients"]), bcc = Addresses(item.Fields["bccRecipients"]);
        Deliveries.Add(new(item.Extra.FirstOrDefault(e => e.Key.EndsWith("CorrespoToken")).Value ?? "", from, to, cc, bcc, item, (bool)item.Fields["isReadReceiptRequested"]!));
        item.Fields["isDraft"] = false;
        foreach (var name in (string[])["sentDateTime", "receivedDateTime"]) item.Fields[name] = Stamp(at);
        if (!KeepsMessageId) item.Fields["internetMessageId"] = $"<{item.Lasting}@service.example>";
        Shift(item, "sentitems");
        (item.From, item.Late) = (at + SentDelay, SentDelay > TimeSpan.Zero);
    }

    static byte[] Whole(Item item)
    {
        if (item.Added.Count == 0) return item.Mime;
        var message = MimeMessage.Load(new MemoryStream(item.Mime));
        var mixed = new Multipart("mixed") { message.Body! };
        foreach (var file in item.Added)
            mixed.Add(new MimePart((string)file["contentType"]!) { Content = new MimeContent(new MemoryStream(Convert.FromBase64String((string)file["contentBytes"]!))), FileName = (string)file["name"]!, ContentTransferEncoding = ContentEncoding.Base64, ContentId = (string?)file["contentId"], ContentDisposition = new((bool)file["isInline"]! ? "inline" : "attachment") { FileName = (string)file["name"]! } });
        message.Body = mixed;
        var output = new MemoryStream();
        message.WriteTo(output);
        return output.ToArray();
    }
}
