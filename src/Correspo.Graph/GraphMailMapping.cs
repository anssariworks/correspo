using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>Properties of a message that Graph has no field for, by the names it takes for them. The three with a name of their own are Correspo's.</summary>
internal static class Extra
{
    const string Correspo = "String {7f0c5f0e-3b1e-4a57-9a53-5b7c1c0f6e21} Name ", Common = "{00062008-0000-0000-C000-000000000046} Id ";
    public const string
        /// <summary>The token of a message on its way out. Both the draft and the sent copy carry it.</summary>
        Token = Correspo + "CorrespoToken",
        /// <summary>What a draft was put into the mailbox with, that is to be finished here or elsewhere.</summary>
        Draft = Correspo + "CorrespoDraft",
        /// <summary>Where the question about a read receipt stands: open, or answered for good.</summary>
        Receipt = Correspo + "CorrespoReceipt",
        /// <summary>Exchange keeps a message that was handed over with this until then.</summary>
        Deferred = "SystemTime 0x3FEF",
        Class = "String 0x001A", InReplyTo = "String 0x1042", References = "String 0x1039", ReceivedBy = "String 0x0040", LastVerb = "Integer 0x1081", Sensitivity = "Integer 0x0036",
        Size = "Integer 0x0E08", LargeSize = "Long 0x0E08", ReminderSet = "Boolean " + Common + "0x8503", Reminder = "SystemTime " + Common + "0x8502", ReminderSignal = "SystemTime " + Common + "0x8560";
    public const string Open = "open", Answered = "answered";

    public static string Expand(params string[] names) => "$expand=" + Uri.EscapeDataString($"singleValueExtendedProperties($filter={string.Join(" or ", names.Select(n => $"id eq '{n}'"))})");
    public static JsonObject Set(string name, string value) => new() { ["id"] = name, ["value"] = value };
    public static string Get(JsonElement message, string name) =>
        List(message, "singleValueExtendedProperties").Where(p => Same(Text(p, "id"), name)).Select(p => Text(p, "value")).FirstOrDefault() ?? "";
    /// <summary>The service gives a name back in its own spelling: "String 0x001A" returns as "String 0x1a".</summary>
    static bool Same(string given, string name)
    {
        int at = given.LastIndexOf("0x", StringComparison.OrdinalIgnoreCase) + 2, wanted = name.LastIndexOf("0x", StringComparison.OrdinalIgnoreCase) + 2;
        return at < 2 || wanted < 2 ? given.Equals(name, StringComparison.OrdinalIgnoreCase)
            : given.AsSpan(0, at).Equals(name.AsSpan(0, wanted), StringComparison.OrdinalIgnoreCase) && given.AsSpan(at).TrimStart('0').Equals(name.AsSpan(wanted).TrimStart('0'), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Pure translation from Graph's messages to Correspo's headers.</summary>
internal static partial class GraphMailMapping
{
    /// <summary>What a meeting message says it is. The field exists on such messages only, so it is asked for under the name of their type.</summary>
    const string Meeting = "microsoft.graph.eventMessage/meetingMessageType";
    static readonly string fields = "$select=id,changeKey,subject,bodyPreview,from,sender,toRecipients,ccRecipients,bccRecipients,replyTo,receivedDateTime,sentDateTime,createdDateTime,lastModifiedDateTime,"
        + "isRead,isDraft,importance,categories,flag,hasAttachments,internetMessageId,conversationId,parentFolderId,isReadReceiptRequested";
    static readonly string extras = "&" + Extra.Expand(Extra.Deferred, Extra.Class, Extra.InReplyTo, Extra.References, Extra.ReceivedBy, Extra.LastVerb, Extra.Sensitivity, Extra.Size, Extra.LargeSize, Extra.ReminderSet, Extra.Reminder, Extra.Token, Extra.Receipt);
    /// <param name="typed">With what a meeting message says it is. A service that refuses the question still tells the class of the message.</param>
    public static string Fields(bool typed) => typed ? fields + "," + Meeting : fields;
    public static string Query(bool typed) => Fields(typed) + extras;

    /// <summary>A change can be reported as an id and little else, for example when only the read state changed. Then the message has to be asked for.</summary>
    public static bool IsWhole(JsonElement m) => m.TryGetProperty("receivedDateTime", out _) && m.TryGetProperty("isDraft", out _) && m.TryGetProperty("singleValueExtendedProperties", out _);

    [GeneratedRegex(@"^<?[0-9a-f]{32}@([^<>\s]+?)>?$")] private static partial Regex OwnId();
    /// <summary>
    /// A draft that exists only while Correspo hands a message over, or a message of its own that waits in the mailbox until its time. Correspo shows that one as the draft it was written as.
    /// For an instant it has no mark yet, and then its message id gives it away.
    /// </summary>
    public static bool IsPassing(JsonElement m, Account owner) => (Yes(m, "isDraft") || GraphMailSending.Moment(Extra.Get(m, Extra.Deferred)) is { } due && Extra.Get(m, Extra.Token).Length > 0 && !(GraphMailSending.Moment(Text(m, "receivedDateTime")) >= due - GraphMailSending.Early)) && (Extra.Get(m, Extra.Token).Length > 0
        || OwnId().Match(Text(m, "internetMessageId")) is { Success: true } id && owner.Identities.Select(i => i.Address.Domain).Append(owner.Address.Domain).Contains(id.Groups[1].Value, StringComparer.OrdinalIgnoreCase));

    /// <param name="note">What Correspo itself keeps about the message, because the service wouldn't.</param>
    public static MessageHeader Header(JsonElement m, MailFolder folder, Account owner, TimeZoneInfo zone, IReadOnlyList<string> files, Note? note)
    {
        bool draft = Yes(m, "isDraft");
        MailAddress from = Person(Address(Part(m, "from"))), sender = Person(Address(Part(m, "sender")));
        if (from is { Name: "", Address: "" }) from = sender;
        DateTimeOffset received = Moment(m, "receivedDateTime") ?? Moment(m, "sentDateTime") ?? Moment(m, "createdDateTime") ?? DateTimeOffset.UnixEpoch;
        // An unsent draft has no sending time yet. Its last edit is the date that means something.
        var sent = (draft ? Moment(m, "lastModifiedDateTime") : null) ?? Moment(m, "sentDateTime") ?? received;
        bool mine = owner.IsSelf(sender.Address) || owner.IsSelf(from.Address);
        // A copy that arrived says for whom. One this account sent doesn't, wherever it was filed afterwards.
        bool outgoing = !draft && (folder.Kind is FolderKind.Sent or FolderKind.Outbox || mine && Extra.Get(m, Extra.ReceivedBy).Length == 0);
        var verb = Extra.Get(m, Extra.LastVerb);
        return new()
        {
            Key = new(owner.Id, Text(m, "id")), FolderId = folder.Id, InternetMessageId = Text(m, "internetMessageId").Trim(),
            InReplyTo = MessageIds(Extra.Get(m, Extra.InReplyTo)).LastOrDefault(), References = MessageIds(Extra.Get(m, Extra.References)), ConversationId = Known(m, "conversationId"),
            Subject = Text(m, "subject"), From = from, Sender = sender.Address != "" && from.Address != "" && !sender.Same(from.Address) ? sender : null,
            ReplyTo = People(m, "replyTo"), To = People(m, "toRecipients"), Cc = People(m, "ccRecipients"), Bcc = People(m, "bccRecipients"),
            Sent = TimeZoneInfo.ConvertTime(sent, zone), Received = TimeZoneInfo.ConvertTime(received, zone), Outgoing = outgoing, Unread = !draft && Part(m, "isRead") is { ValueKind: JsonValueKind.False } && note is not { Read: true }, Draft = draft,
            Replied = verb is "102" or "103", Forwarded = verb == "104",
            Importance = Text(m, "importance").ToLowerInvariant() switch { "high" => Importance.High, "low" => Importance.Low, _ => Importance.Normal },
            Sensitivity = Extra.Get(m, Extra.Sensitivity) switch { "1" => Sensitivity.Personal, "2" => Sensitivity.Private, "3" => Sensitivity.Confidential, _ => Sensitivity.Normal },
            Flag = Flag(m, zone, note), Kind = Kind(Extra.Get(m, Extra.Class), Text(m, "@odata.type"), Text(m, "meetingMessageType")),
            Categories = [.. List(m, "categories").Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!.Trim()).Where(c => c.Length > 0).Distinct()],
            AttachmentNames = files, Preview = Line(Text(m, "bodyPreview")),
            Size = long.TryParse(Extra.Get(m, Extra.LargeSize), CultureInfo.InvariantCulture, out long large) ? large : long.TryParse(Extra.Get(m, Extra.Size), CultureInfo.InvariantCulture, out long size) ? size : 0,
            ReadReceiptRequested = !draft && !outgoing && Asks(m, note), Stamp = Text(m, "changeKey")
        };
    }

    /// <summary>
    /// Correspo takes the request off a message before it marks it as read, so that Exchange doesn't answer by itself, and notes that the question is open.
    /// A message that was read somewhere else without such a note was dealt with there.
    /// </summary>
    public static bool Asks(JsonElement m, Note? note) => (Extra.Get(m, Extra.Receipt), note?.Receipt) switch
    {
        (Extra.Answered, _) or (_, Extra.Answered) => false, (Extra.Open, _) or (_, Extra.Open) => true, _ => Yes(m, "isReadReceiptRequested") && Part(m, "isRead") is { ValueKind: JsonValueKind.False }
    };

    public static DateTimeOffset? Moment(JsonElement m, string name) =>
        DateTimeOffset.TryParse(Text(m, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && at.Year is > 1601 and < 4500 ? at : null;

    static MailAddress[] People(JsonElement m, string name) => [.. List(m, name).Select(p => Person(Address(p))).Where(p => p.Address.Length > 0 || p.Name.Length > 0)];
    /// <summary>Some people of the organisation come with a directory path in place of an address. Mail can't go there, and nobody wants to read it.</summary>
    static MailAddress Person(MailAddress given)
    {
        bool Path(string text) => text.StartsWith("/o=", StringComparison.OrdinalIgnoreCase) || text.StartsWith("/cn=", StringComparison.OrdinalIgnoreCase);
        var (name, address) = (given.Name.Trim(), given.Address.Trim());
        return new(Path(name) ? "" : name, address.Contains('@') && !Path(address) ? address : "");
    }

    [GeneratedRegex(@"<[^<>\s]+>")] private static partial Regex MessageIdPattern();
    static string[] MessageIds(string text) => MessageIdPattern().Matches(text) is { Count: > 0 } found ? [.. found.Select(f => f.Value).Distinct()]
        : text.Trim() is { Length: > 0 } bare && bare.Contains('@') && !bare.Any(char.IsWhiteSpace) ? [bare] : [];

    [GeneratedRegex(@"[\s\u200B\u200C\uFEFF\u034F\u00AD]+")] private static partial Regex Blank();
    /// <summary>One line of preview. Newsletters pad theirs with invisible characters. Joiners inside a word are kept, since Persian spelling needs them.</summary>
    static string Line(string text) => Blank().Replace(text, m => m.Value == "\u200C" ? m.Value : " ").Trim(' ', '\u200C');

    /// <summary>The class of the message, the shape Graph gives it and what Graph calls the meeting message each say what it is. Any one of them is enough.</summary>
    internal static ItemKind Kind(string type, string shape, string meeting)
    {
        const StringComparison Any = StringComparison.OrdinalIgnoreCase;
        var kind = ItemKinds.OfClass(type);
        if (kind != ItemKind.Mail || !shape.Contains("eventMessage", Any) && (meeting.Length == 0 || meeting.Equals("none", Any))) return kind;
        if (meeting.Contains("cancel", Any)) return ItemKind.MeetingCancelled;
        if (shape.EndsWith("Request", Any) || meeting.Equals("meetingRequest", Any)) return ItemKind.MeetingRequest;
        // Requests and answers have shapes of their own. A bare one that says nothing more is a cancellation.
        return shape.EndsWith("Response", Any) || meeting.Length > 0 ? ItemKind.MeetingResponse : ItemKind.MeetingCancelled;
    }

    // Flags. A due date is a calendar day with no zone attached. A reminder is a moment.

    /// <summary>The reminder as the service has it, to notice when another program sets one.</summary>
    public static string Reminding(JsonElement m) => Extra.Get(m, Extra.ReminderSet).Equals("true", StringComparison.OrdinalIgnoreCase) ? Extra.Get(m, Extra.Reminder) : "";
    public static readonly string ReminderState = "$select=id&" + Extra.Expand(Extra.ReminderSet, Extra.Reminder);

    static FollowUp Flag(JsonElement m, TimeZoneInfo zone, Note? note)
    {
        var state = Part(m, "flag") is { } flag ? Text(flag, "flagStatus").ToLowerInvariant() switch { "flagged" => FlagState.Flagged, "complete" => FlagState.Complete, _ => FlagState.None } : FlagState.None;
        if (state == FlagState.None) return FollowUp.None;
        DateTimeOffset? reminder = note is { Seen: { } seen } && seen == Reminding(m) ? note.Reminder
            : DateTimeOffset.TryParse(Reminding(m), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && at.Year is > 1601 and < 4500 ? at : null;
        return new(state, Part(Part(m, "flag")!.Value, "dueDateTime") is { } due ? Day(due, zone) : null, reminder is { } moment ? TimeZoneInfo.ConvertTime(moment, zone) : null);
    }

    static DateTimeOffset? Day(JsonElement due, TimeZoneInfo zone)
    {
        if (!DateTime.TryParse(Text(due, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) || at.Year is <= 1601 or >= 4500) return null;
        // Some programs store the local midnight as a moment, which in UTC falls on the day before or on another hour.
        if (at.TimeOfDay != TimeSpan.Zero && Text(due, "timeZone") is "UTC" or "Etc/UTC") at = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(at, DateTimeKind.Utc), zone);
        var day = DateTime.SpecifyKind(at.Date, DateTimeKind.Unspecified);
        return new(day, zone.GetUtcOffset(day));
    }

    public static JsonObject Patch(FollowUp flag)
    {
        var set = new JsonObject { ["flagStatus"] = flag.State switch { FlagState.Flagged => "flagged", FlagState.Complete => "complete", _ => "notFlagged" } };
        if (flag is { State: FlagState.Flagged, Due: { } due })
            foreach (var name in (string[])["startDateTime", "dueDateTime"]) set[name] = new JsonObject { ["dateTime"] = due.ToString("yyyy-MM-dd'T00:00:00'", CultureInfo.InvariantCulture), ["timeZone"] = "UTC" };
        return new() { ["flag"] = set };
    }
    /// <summary>The service has no field for a reminder, so it goes where Outlook keeps it.</summary>
    public static JsonArray Remind(FollowUp flag)
    {
        var extra = new JsonArray(Extra.Set(Extra.ReminderSet, flag is { State: FlagState.Flagged, Reminder: not null } ? "true" : "false"));
        if (flag is { State: FlagState.Flagged, Reminder: { } reminder })
            foreach (var name in (string[])[Extra.Reminder, Extra.ReminderSignal]) extra.Add(Extra.Set(name, reminder.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
        return extra;
    }
}
