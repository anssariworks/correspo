using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Correspo.Formats;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>
/// Sends a message exactly once. It becomes a draft first, with its token in a property that also the sent copy keeps, and then that draft is sent. So the mailbox itself
/// can always say what became of a token: a sent copy, still a draft, or nothing. What was asked for in this session is remembered too, because it settles most doubts sooner.
/// </summary>
internal sealed class GraphMailSending(GraphClient client, GraphMailFolders tree, GraphMailNotes notes, Account owner, TimeProvider clock, Action sent)
{
    /// <summary>
    /// How long a request without an answer may still take effect: a draft that was handed over may yet be sent, a new draft may yet appear, and for a token from an earlier
    /// session, about which nothing is known, a sent copy may yet turn up.
    /// </summary>
    internal static readonly TimeSpan Settled = TimeSpan.FromMinutes(2), Appears = TimeSpan.FromSeconds(20), Earlier = TimeSpan.FromMinutes(5);
    const int Small = 3 << 20, Chunk = 10 * 320 << 10, Tries = 3, Remembered = 200;

    /// <summary>A copy that arrived in a folder this much before its time, or later, is one that was sent. The clocks of two servers may differ a little.</summary>
    internal static readonly TimeSpan Early = TimeSpan.FromMinutes(1);
    /// <summary>So close to its time a message may already be on its way out, and nobody could say whether taking it away came first.</summary>
    static readonly TimeSpan Leaving = TimeSpan.FromSeconds(30);

    enum Step { Unasked, Drafted, HandedOver }

    /// <summary>What this session knows about one token.</summary>
    sealed class Trace
    {
        public readonly SemaphoreSlim Turn = new(1, 1);
        public volatile bool Submitting;
        /// <summary>False until this session itself asked for something. An earlier one may have done anything with the token.</summary>
        public bool Ours;
        /// <summary>The token is new, or it was already answered that nothing came of it. So finding nothing needs no waiting.</summary>
        public bool New;
        /// <summary>Somebody asked about it before it was handed over here, so it isn't new.</summary>
        public bool Asked;
        public Step Step;
        public string? Draft, MessageId;
        /// <summary>A draft may have been made although nobody heard of it.</summary>
        public bool Stray;
        /// <summary>The draft was told to go at a time when it wasn't going to be sent any more.</summary>
        public bool Withdrawn;
        /// <summary>The service took it and keeps it until its time.</summary>
        public bool Held;
        /// <summary>When a scheduled message was found neither waiting nor sent for the first time.</summary>
        public long? Missed;
        /// <summary>Waiting copies that were deleted. By their id they can stay readable for a while, in a folder nobody sees.</summary>
        public readonly HashSet<string> Erased = [];
        public MessageKey? Sent, Receipt;
        public long At;
    }

    readonly Dictionary<string, Trace> traces = new(StringComparer.Ordinal);

    Trace Of(string token)
    {
        lock (traces)
        {
            if (traces.TryGetValue(token, out var known)) return known;
            if (traces.Count >= Remembered)
                foreach (var (old, _) in traces.Where(t => t.Value is { Sent: not null, Stray: false, Receipt: null } && clock.GetElapsedTime(t.Value.At) > TimeSpan.FromHours(1)).ToArray()) traces.Remove(old);
            return traces[token] = new() { At = clock.GetTimestamp() };
        }
    }

    static bool IsToken(string? token) => token is { Length: > 0 and <= 100 } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public async Task<SubmitResult> SubmitAsync(Submission s, CancellationToken cancel)
    {
        if (Obstacle(s) is { } reason) return new(SubmitOutcome.Rejected, reason);
        var trace = Of(s.Token);
        await trace.Turn.WaitAsync(cancel).ConfigureAwait(false);
        trace.Submitting = true;
        bool looked = false;
        try
        {
            trace.MessageId = s.InternetMessageId;
            trace.New |= !trace.Asked;
            switch (await FindOutAsync(s.Token, trace, cancel).ConfigureAwait(false))
            {
                case SubmissionState.Accepted: return new(SubmitOutcome.Accepted, SentItem: trace.Sent);
                case SubmissionState.Pending: return new(SubmitOutcome.Unknown);
            }
            looked = true;
            (trace.Ours, trace.Step, trace.Draft, trace.Withdrawn) = (true, Step.Unasked, null, false);
            await HandOverAsync(s, Parcel.Pack(s), trace, cancel).ConfigureAwait(false);
            if (trace.Held) return new(SubmitOutcome.Accepted);
            return trace.Sent != null ? new(SubmitOutcome.Accepted, SentItem: trace.Sent) : new(SubmitOutcome.Unknown);
        }
        catch (MailException ex) { return new(SubmitOutcome.Rejected, ex.Message); }
        // A refusal counts only when it is about this message and nothing of it is left in the mailbox. Otherwise the question about the token clears it away first.
        catch (GraphException ex) { return new(looked && trace.Step == Step.Unasked && IsFinal(ex) ? SubmitOutcome.Rejected : SubmitOutcome.Unknown, Words(ex)); }
        // Whatever else goes wrong says nothing about the message, and an exception would pass for a refusal.
        catch (InvalidOperationException) { return new(SubmitOutcome.Unknown); }
        finally { trace.Submitting = false; trace.Turn.Release(); }
    }

    string? Obstacle(Submission s) =>
        s.Account != owner.Id ? "The account this message was written from isn't available any more."
        : !IsToken(s.Token) ? "The message has no submission token."
        : s.To.Count + s.Cc.Count + s.Bcc.Count == 0 ? "Add at least one recipient."
        : s.SharedMailbox != null ? owner.Identities.Any(i => i.Address.Same(s.From.Address) && i.SharedMailbox == s.SharedMailbox) ? null : "You don't have permission to send from that address."
        : owner.IsSelf(s.From.Address) ? null : "You don't have permission to send from that address.";

    /// <summary>Whether trying the same again would only meet the same refusal.</summary>
    static bool IsFinal(GraphException ex) => !ex.Lost && ex.Error is MailError.Rejected or MailError.TooLarge or MailError.AccessDenied or MailError.Invalid or MailError.NotSupported;
    static string Words(GraphException ex) => ex.Code switch
    {
        "ErrorSendAsDenied" => "You don't have permission to send from that address.",
        "ErrorMessageSizeExceeded" => "This message is larger than your organisation allows. Remove an attachment or share a link instead.",
        "ErrorInvalidRecipients" => "Microsoft 365 didn't accept one of the recipients. Check the addresses.",
        _ => ex.Message
    };

    // ---- One message on its way ----

    async Task HandOverAsync(Submission s, Parcel parcel, Trace trace, CancellationToken cancel)
    {
        bool stray = trace.Stray;
        (trace.Step, trace.At, trace.Stray) = (Step.Drafted, clock.GetTimestamp(), true);
        try
        {
            var bytes = Encoding.ASCII.GetBytes(Convert.ToBase64String(parcel.Mime));
            var draft = await client.SendAsync(HttpMethod.Post, "me/messages", () => new ByteArrayContent(bytes) { Headers = { ContentType = new("text/plain") } }, cancel, GraphClient.LastingIds).ConfigureAwait(false);
            try { using var read = JsonDocument.Parse(draft); trace.Draft = Known(read.RootElement, "id"); }
            catch (JsonException ex) { throw GraphClient.Unreadable(true, ex); }
            if (trace.Draft == null) throw GraphClient.Unreadable(true);
            trace.Stray = stray;
        }
        catch (GraphException ex) when (!ex.Lost) { (trace.Step, trace.Stray) = (Step.Unasked, stray); throw Vanished(ex); }
        var path = "me/messages/" + Id(trace.Draft);
        // Decided once, so that a time that passes meanwhile doesn't make half a scheduled message.
        bool later = s.DeferUntil > clock.GetUtcNow();
        try
        {
            Compare(s, await AddressAsync(path, Address(s, parcel, later), cancel).ConfigureAwait(false));
            if (parcel.Files.Count > 0)
            {
                int held = await CountAsync(path, cancel).ConfigureAwait(false);
                foreach (var file in parcel.Files) await AttachAsync(path, file, held++, cancel).ConfigureAwait(false);
                if (await CountAsync(path, cancel).ConfigureAwait(false) != held) throw new GraphException(MailError.Rejected, "Microsoft 365 didn't keep every attachment, so nothing was sent. Try again.");
            }
        }
        catch (GraphException ex) { await ClearAsync(trace, cancel).ConfigureAwait(false); throw Vanished(ex); }

        (trace.Step, trace.At) = (Step.HandedOver, clock.GetTimestamp());
        try { await client.SendAsync(HttpMethod.Post, path + "/send", null, cancel, GraphClient.LastingIds).ConfigureAwait(false); }
        catch (GraphException ex) when (ex.Lost && later) { return; } // A message that waits can look like a draft that was never handed over, so only time tells.
        catch (GraphException ex) when (ex.Lost)
        {
            // Often only the answer was lost, and the message says so itself.
            if (!IsDraft(await client.GetAsync(path + "?$select=id,isDraft", cancel, GraphClient.LastingIds).ConfigureAwait(false))) Accept(trace, trace.Draft);
            return;
        }
        catch (GraphException ex)
        {
            trace.Step = Step.Drafted;
            await ClearAsync(trace, cancel).ConfigureAwait(false);
            throw Vanished(ex);
        }
        if (later) trace.Held = true; else Accept(trace, trace.Draft);
    }

    void Accept(Trace trace, string id)
    {
        (trace.Sent, trace.At) = (new(owner.Id, id), clock.GetTimestamp());
        sent();
    }

    /// <summary>A new draft can take a few seconds until every part of the service knows it.</summary>
    internal async Task<JsonElement> AddressAsync(string path, JsonObject envelope, CancellationToken cancel)
    {
        for (int attempt = 1; ; attempt++)
            try { return await GraphMailBatch.TwiceAsync(() => client.PatchAsync(path, envelope, cancel, GraphClient.LastingIds)).ConfigureAwait(false); }
            catch (GraphException ex) when (ex.Error == MailError.NotFound && attempt <= Tries) { await Task.Delay(TimeSpan.FromSeconds(1 << attempt), clock, cancel).ConfigureAwait(false); }
    }

    /// <summary>Something that isn't found although it was there a moment ago hasn't been refused. It is worth another try from the start.</summary>
    static GraphException Vanished(GraphException ex) => ex.Error == MailError.NotFound ? new(MailError.Timeout, ex.Message, ex.Status, ex.Code, inner: ex) : ex;

    /// <summary>A missing answer to this question must not count as "sent".</summary>
    internal static bool IsDraft(JsonElement m) => Part(m, "isDraft") is { ValueKind: JsonValueKind.True or JsonValueKind.False } value ? value.GetBoolean() : throw GraphClient.Unreadable();

    /// <summary>The envelope. Bcc stands nowhere else, and the mark lets the token be found again.</summary>
    JsonObject Address(Submission s, Parcel parcel, bool later)
    {
        var set = Envelope(s); set["singleValueExtendedProperties"] = new JsonArray(Extra.Set(Extra.Token, s.Token));
        if (later) set["singleValueExtendedProperties"]!.AsArray().Add(Extra.Set(Extra.Deferred, s.DeferUntil!.Value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
        if (!owner.Address.Same(s.From.Address)) set["from"] = Person(s.From);
        if (s.InternetMessageId.Length > 0) set["internetMessageId"] = s.InternetMessageId;
        if (parcel.ReadReceipt) set["isReadReceiptRequested"] = true;
        if (parcel.DeliveryReceipt) set["isDeliveryReceiptRequested"] = true;
        return set;
    }

    internal static JsonObject Person(MailAddress p) => new() { ["emailAddress"] = p.Name.Length > 0 ? new() { ["name"] = p.Name, ["address"] = p.Address } : new JsonObject { ["address"] = p.Address } };
    internal JsonObject Envelope(Submission s)
    {
        static JsonArray People(IReadOnlyList<MailAddress> list) => new([.. list.Select(p => (JsonNode)Person(p))]);
        return new() { ["toRecipients"] = People(s.To), ["ccRecipients"] = People(s.Cc), ["bccRecipients"] = People(s.Bcc) };
    }

    /// <summary>Before anything goes out: does the draft name everybody it should, and the sender that was asked for?</summary>
    void Compare(Submission s, JsonElement draft)
    {
        foreach (var (name, people) in new[] { ("toRecipients", s.To), ("ccRecipients", s.Cc), ("bccRecipients", s.Bcc) })
            if (Part(draft, name) is { ValueKind: JsonValueKind.Array } list && list.GetArrayLength() != people.Count) throw new GraphException(MailError.Rejected, "Microsoft 365 didn't take over every recipient, so nothing was sent. Check the addresses.");
        // The account's own address can have several forms. Any other one is a choice that must not be replaced without a word.
        if (!owner.Address.Same(s.From.Address) && Part(draft, "from") is { } from && !Said.Address(from).Same(s.From.Address)) throw new GraphException(MailError.Rejected, "Microsoft 365 would send this from another address than the one you chose, so nothing was sent.");
    }

    internal async Task<int> CountAsync(string path, CancellationToken cancel)
    {
        int count = 0;
        await foreach (var page in client.PagesAsync(path + "/attachments?$select=id&$top=100", cancel, GraphClient.LastingIds).ConfigureAwait(false)) count += List(page, "value").Count();
        return count;
    }

    /// <param name="held">How many files the draft has without this one, which tells after a lost answer whether it arrived.</param>
    internal async Task AttachAsync(string path, Heavy file, int held, CancellationToken cancel)
    {
        for (int attempt = 1; ; attempt++)
            try
            {
                if (file.Bytes.Length < Small)
                    await client.PostAsync(path + "/attachments", new JsonObject
                    {
                        ["@odata.type"] = "#microsoft.graph.fileAttachment", ["name"] = file.Name, ["contentType"] = file.Type, ["isInline"] = file.Inline, ["contentId"] = file.ContentId, ["contentBytes"] = Convert.ToBase64String(file.Bytes)
                    }, cancel, GraphClient.LastingIds).ConfigureAwait(false);
                else await UploadAsync(path, file, cancel).ConfigureAwait(false);
                return;
            }
            catch (GraphException ex) when (attempt < Tries && !IsFinal(ex) && ex.Error != MailError.SignInRequired)
            {
                if (await CountAsync(path, cancel).ConfigureAwait(false) > held) return;
            }
    }

    async Task UploadAsync(string path, Heavy file, CancellationToken cancel)
    {
        var item = new JsonObject { ["attachmentType"] = "file", ["name"] = file.Name, ["size"] = file.Bytes.Length, ["contentType"] = file.Type, ["isInline"] = file.Inline };
        if (file.ContentId != null) item["contentId"] = file.ContentId;
        var session = await client.PostAsync(path + "/attachments/createUploadSession", new JsonObject { ["AttachmentItem"] = item }, cancel, GraphClient.LastingIds).ConfigureAwait(false);
        var address = Known(session, "uploadUrl") ?? throw GraphClient.Unreadable(true);
        for (int at = 0; at < file.Bytes.Length; at += Chunk)
        {
            int from = at, length = Math.Min(Chunk, file.Bytes.Length - at);
            try
            {
                await client.SendAsync(HttpMethod.Put, address, () => new ByteArrayContent(file.Bytes, from, length)
                {
                    Headers = { ContentType = new("application/octet-stream"), ContentRange = new ContentRangeHeaderValue(from, from + length - 1, file.Bytes.Length) }
                }, cancel, signed: false).ConfigureAwait(false);
            }
            // A refusal here is about the upload, which may have run out, and not about the file. A new one can still work.
            catch (GraphException ex) when (ex.Status is >= 400 and < 500 and not (413 or 429)) { throw new GraphException(MailError.Timeout, ex.Message, ex.Status, ex.Code, inner: ex); }
        }
    }

    /// <summary>Takes back a draft that was never handed over. When that fails, the question about the token tries again.</summary>
    async Task ClearAsync(Trace trace, CancellationToken cancel)
    {
        var reply = (await tree.EraseAsync([trace.Draft!], cancel).ConfigureAwait(false))[0];
        if (reply.Problem == null || reply.Missing) (trace.Step, trace.Draft) = (Step.Unasked, null);
        // One that couldn't be found may only be late.
        trace.Stray |= reply.Missing;
    }

    // ---- What became of it ----

    public async Task<SubmissionState> StateAsync(string token, CancellationToken cancel)
    {
        if (!IsToken(token)) return SubmissionState.NotFound;
        var trace = Of(token);
        if (trace.Submitting) return SubmissionState.Pending;
        await trace.Turn.WaitAsync(cancel).ConfigureAwait(false);
        try { trace.Asked = true; return await FindOutAsync(token, trace, cancel).ConfigureAwait(false); }
        finally { trace.Turn.Release(); }
    }

    /// <summary>Answers NotFound only when the message isn't there and nothing that was asked for can still bring it. A draft that was left behind is taken away first.</summary>
    async Task<SubmissionState> FindOutAsync(string token, Trace trace, CancellationToken cancel)
    {
        if (trace.Sent != null || trace.Held) return SubmissionState.Accepted;
        var (sent, drafts) = await LookAsync(token, trace, cancel).ConfigureAwait(false);
        // A message that waits in the Outbox isn't a draft any more, and hasn't gone either.
        if (sent != null && await HeldAsync(sent, cancel).ConfigureAwait(false)) { trace.Held = true; return SubmissionState.Accepted; }
        if (sent != null) { Accept(trace, trace.Draft ?? sent); return SubmissionState.Accepted; }
        var quiet = clock.GetElapsedTime(trace.At);
        if (drafts.Count > 0)
        {
            if (!(trace.Ours && trace.Step != Step.HandedOver) && quiet < Settled) return SubmissionState.Pending;
            var replies = await tree.EraseAsync(drafts, cancel).ConfigureAwait(false);
            // One that left in this very moment may have been sent after all, so the waiting starts again.
            if (replies.Any(r => r.Problem != null)) { if (replies.Any(r => r.Missing)) trace.At = clock.GetTimestamp(); return SubmissionState.Pending; }
            // A deleted draft can stay readable by its id for a while.
            (trace.Withdrawn, trace.Draft) = (true, null);
            return SubmissionState.NotFound;
        }
        if (trace.Withdrawn || trace.Ours && trace.Step == Step.Unasked) return SubmissionState.NotFound;
        if (trace.Ours && trace.Step == Step.Drafted) return quiet < Appears ? SubmissionState.Pending : SubmissionState.NotFound;
        if (!trace.Ours && trace.New) return SubmissionState.NotFound;
        if (quiet < (trace.Ours ? Settled : Earlier)) return SubmissionState.Pending;
        var bin = await BinAsync(token, cancel).ConfigureAwait(false);
        if (bin.FirstOrDefault(m => !IsDraft(m)) is { ValueKind: JsonValueKind.Object } copy) { Accept(trace, Text(copy, "id")); return SubmissionState.Accepted; }
        // It was handed over, and the draft has gone. That speaks for sent, but only the copy proves it.
        if (trace.Ours && bin.Length == 0) return SubmissionState.Pending;
        trace.New = true;
        return SubmissionState.NotFound;
    }

    // ---- Messages that wait for their time ----

    /// <summary>
    /// What became of a message the service accepted for later. Where Exchange keeps it, and whether it calls it a draft meanwhile, is written nowhere. So a copy counts as sent when it is in Sent Items, or
    /// anywhere else but among the drafts and dated at its time. Whatever is found and isn't that still waits.
    /// </summary>
    public async Task<SubmissionState> ReleasedAsync(string token, DateTimeOffset due, CancellationToken cancel)
    {
        if (!IsToken(token)) return SubmissionState.NotFound;
        var trace = Of(token); await trace.Turn.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (trace.Sent != null) return SubmissionState.Accepted;
            var (sent, waiting, _) = await WhereAsync(token, trace, due, cancel).ConfigureAwait(false);
            if (sent != null) { trace.Held = false; Accept(trace, sent); return SubmissionState.Accepted; }
            if (waiting.Count > 0) { trace.Missed = null; return SubmissionState.Pending; }
            // Between leaving and its copy in Sent Items a moment can pass.
            trace.Missed ??= clock.GetTimestamp();
            return clock.GetElapsedTime(trace.Missed.Value) < Settled ? SubmissionState.Pending : SubmissionState.NotFound;
        }
        finally { trace.Turn.Release(); }
    }

    /// <summary>Takes a waiting message away for good, and says so only when no copy of it has gone out.</summary>
    public async Task<bool> WithdrawAsync(string token, CancellationToken cancel)
    {
        if (!IsToken(token)) return false;
        var trace = Of(token); await trace.Turn.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (trace.Withdrawn) return true;
            if (trace.Sent != null) return false;
            var (sent, waiting, _) = await WhereAsync(token, trace, null, cancel).ConfigureAwait(false);
            if (sent != null) return false;
            foreach (var id in waiting)
                if (Moment(Extra.Get(await client.GetAsync($"me/messages/{Id(id)}?$select=id&{Extra.Expand(Extra.Deferred)}", cancel, GraphClient.LastingIds).ConfigureAwait(false), Extra.Deferred)) is { } due && due - clock.GetUtcNow() < Leaving) return false;
            var replies = await tree.EraseAsync(waiting, cancel).ConfigureAwait(false);
            for (int i = 0; i < replies.Length; i++) if (replies[i].Problem == null || replies[i].Missing) trace.Erased.Add(waiting[i]);
            if (replies.FirstOrDefault(r => r.Problem != null && !r.Missing) is { Problem: { } problem }) throw problem;
            var after = await WhereAsync(token, trace, null, cancel).ConfigureAwait(false);
            if (after.Sent != null || after.Waiting.Count > 0) return false;
            // What was deleted here shouldn't lie among the user's own deleted mail. It can't go out from there, so this decides nothing.
            if (after.Binned.Count > 0) await tree.EraseAsync(after.Binned, cancel).ConfigureAwait(false);
            (trace.Held, trace.Ours, trace.Step, trace.Draft, trace.Withdrawn) = (false, true, Step.Unasked, null, true);
            return true;
        }
        finally { trace.Turn.Release(); }
    }

    /// <summary>Whether the service took this message for a time that is still to come.</summary>
    async Task<bool> HeldAsync(string id, CancellationToken cancel)
    {
        try { return Moment(Extra.Get(await client.GetAsync($"me/messages/{Id(id)}?$select=id&{Extra.Expand(Extra.Deferred)}", cancel, GraphClient.LastingIds).ConfigureAwait(false), Extra.Deferred)) > clock.GetUtcNow(); }
        catch (GraphException ex) when (ex.Error == MailError.NotFound) { return false; }
    }

    internal static DateTimeOffset? Moment(string said) => DateTimeOffset.TryParse(said, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at : null;

    async Task<(string? Sent, List<string> Waiting, List<string> Binned)> WhereAsync(string token, Trace trace, DateTimeOffset? due, CancellationToken cancel)
    {
        var found = await FindAsync(token, trace, cancel, true).ConfigureAwait(false);
        string? sentItems = await tree.StandardAsync(FolderKind.Sent, cancel).ConfigureAwait(false), drafts = await tree.StandardAsync(FolderKind.Drafts, cancel).ConfigureAwait(false),
            outbox = await tree.StandardAsync(FolderKind.Outbox, cancel).ConfigureAwait(false), bin = await tree.StandardAsync(FolderKind.Deleted, cancel).ConfigureAwait(false);
        string? sent = null; List<string> waiting = [], binned = [];
        foreach (var m in found)
        {
            var place = Text(m, "parentFolderId"); var id = Text(m, "id"); bool draft = IsDraft(m), dated = due == null || Moment(Text(m, "receivedDateTime")) >= due - Early;
            if (trace.Erased.Contains(id) && place != sentItems) { if (place == bin && !binned.Contains(id)) binned.Add(id); continue; }
            if (place == sentItems && !draft || !draft && place != drafts && place != outbox && dated && !(place == bin && due == null)) sent ??= id;
            // One in Deleted Items was taken away in Outlook and won't go out. The same goes for one that lies where nothing waits, long after its time.
            else if (place != bin && !waiting.Contains(id) && (place == drafts || place == outbox || due == null || clock.GetUtcNow() < due + Earlier)) waiting.Add(id);
        }
        return (sent, waiting, binned);
    }

    const string Fields = "$select=id,isDraft,parentFolderId,receivedDateTime&$top=10";
    static string Marked(string folder, string token) => $"me/mailFolders/{folder}/messages?{Fields}&$filter=" + Uri.EscapeDataString($"singleValueExtendedProperties/Any(ep: ep/id eq '{Extra.Token}' and ep/value eq '{token}')");

    /// <summary>
    /// Looks for the token wherever it can be: by the mark in Drafts, Sent Items and Deleted Items, by the message id everywhere, and by the id of the draft. A draft is without its mark for an instant,
    /// and a list can lag behind.
    /// </summary>
    async Task<(string? Sent, List<string> Drafts)> LookAsync(string token, Trace trace, CancellationToken cancel)
    {
        var found = await FindAsync(token, trace, cancel).ConfigureAwait(false);
        return (found.Where(m => !IsDraft(m)).Select(m => Text(m, "id")).FirstOrDefault(), [.. found.Where(IsDraft).Select(m => Text(m, "id")).Distinct()]);
    }

    /// <param name="waiting">Also among what waits to go out.</param>
    async Task<List<JsonElement>> FindAsync(string token, Trace trace, CancellationToken cancel, bool waiting = false)
    {
        var names = owner.Identities.Select(i => i.Address.Domain).Append(owner.Address.Domain).Append("correspo.invalid").Where(d => d.Length > 0).Select(d => $"<{token}@{d}>").Append(trace.MessageId ?? "").Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
        List<Call> calls = [Call.Get(Marked("sentitems", token)), Call.Get(Marked("drafts", token)), Call.Get(Marked("deleteditems", token)),
            Call.Get($"me/messages?{Fields}&$filter=" + Uri.EscapeDataString(string.Join(" or ", names.Select(n => $"internetMessageId eq '{n.Replace("'", "''")}'"))))];
        if (waiting) calls.Add(Call.Get(Marked("outbox", token)));
        int one = calls.Count; if (trace.Draft != null) calls.Add(Call.Get($"me/messages/{Id(trace.Draft)}?$select=id,isDraft,parentFolderId,receivedDateTime"));
        var replies = await client.BatchAsync(calls, cancel).ConfigureAwait(false);
        List<JsonElement> found = [];
        for (int i = 0; i < replies.Length; i++)
            if (i == one) { if (!replies[i].Missing) found.Add(replies[i].Need()); }
            else if (Part(replies[i].Need(), "value") is { ValueKind: JsonValueKind.Array } list) found.AddRange(list.EnumerateArray());
            else throw GraphClient.Unreadable();
        return found;
    }

    /// <summary>What was deleted for good, sent copies among it. Empty as well when this mailbox doesn't let Correspo look there.</summary>
    async Task<JsonElement[]> BinAsync(string token, CancellationToken cancel)
    {
        try { return [.. List(await client.GetAsync(Marked("recoverableitemsdeletions", token), cancel, GraphClient.LastingIds).ConfigureAwait(false), "value")]; }
        catch (GraphException ex) when (ex.Error is MailError.NotFound or MailError.Invalid or MailError.AccessDenied) { return []; }
    }

    // ---- Receipts ----

    /// <summary>
    /// Sends the one receipt a message can bring. Its token comes from the message, so however often the answer is given, there is never a second one.
    /// </summary>
    public async Task<ItemResult> ReceiptAsync(MessageKey key, string? junk, CancellationToken cancel)
    {
        var path = "me/messages/" + Id(key.Id);
        var m = await client.GetAsync($"{path}?$select=id,subject,from,sender,internetMessageId,internetMessageHeaders,parentFolderId&{Extra.Expand(Extra.Receipt)}", cancel, GraphClient.LastingIds).ConfigureAwait(false);
        if (Extra.Get(m, Extra.Receipt) == Extra.Answered || notes[key.Id]?.Receipt == Extra.Answered) return new(key, true);
        if (junk != null && Text(m, "parentFolderId") == junk) return new(key, false, MailError.Invalid, "Receipts aren't sent for junk mail.");
        var header = List(m, "internetMessageHeaders").FirstOrDefault(h => Text(h, "name").Equals("Disposition-Notification-To", StringComparison.OrdinalIgnoreCase));
        // People in the same organisation ask without a header.
        var asked = Receipts.AskedBy(Encoding.UTF8.GetBytes($"Disposition-Notification-To: {Text(header, "value").ReplaceLineEndings(" ")}\r\n\r\n")) ?? (Said.Address(Part(m, "sender")) is { Address.Length: > 0 } sender ? sender : Said.Address(Part(m, "from")));
        if (!asked.Address.Contains('@')) return new(key, false, MailError.Invalid, "The message doesn't say where a receipt should go.");
        var token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("receipt " + key.Id)), 0, 16);
        var mime = Receipts.Build(owner.Address, asked, Text(m, "internetMessageId"), Text(m, "subject"), TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone), token);
        var result = await SubmitAsync(new(owner.Id, token, owner.Address, [asked], [], [], mime, $"<{token}@{(owner.Address.Domain.Length > 0 ? owner.Address.Domain : "correspo.invalid")}>"), cancel).ConfigureAwait(false);
        if (result.Outcome == SubmitOutcome.Rejected) return new(key, false, MailError.Rejected, result.Message);
        var trace = Of(token);
        if (result.Outcome == SubmitOutcome.Unknown && trace.Step == Step.Unasked) return new(key, false, MailError.Offline, result.Message ?? "The receipt wasn't sent. Try again.");
        trace.Receipt = key;
        if (result.Outcome == SubmitOutcome.Unknown) return new(key, false, MailError.Timeout, "It isn't certain yet whether the receipt was sent. Correspo keeps looking, and never sends a second one.");
        await NoteAsync(trace, cancel).ConfigureAwait(false);
        return new(key, true);
    }

    /// <summary>The answer is final, so nothing asks again, here or in Exchange.</summary>
    async Task NoteAsync(Trace trace, CancellationToken cancel)
    {
        var reply = (await notes.SettleAsync(client, [trace.Receipt!.Value.Id], _ => Extra.Answered, cancel).ConfigureAwait(false))[0];
        if (reply.Problem == null || reply.Missing || GraphMailNotes.IsRefused(reply)) trace.Receipt = null;
    }

    /// <summary>Clears up after lost answers in the background: notes a receipt that turned out to be sent, and takes away a draft that appeared after nobody waited for it any more.</summary>
    public async Task TidyAsync(CancellationToken cancel)
    {
        KeyValuePair<string, Trace>[] open;
        lock (traces) open = [.. traces.Where(t => t.Value.Receipt != null || t.Value.Stray)];
        foreach (var (token, trace) in open)
        {
            if (!await trace.Turn.WaitAsync(0, cancel).ConfigureAwait(false)) continue;
            try
            {
                if (trace.Receipt != null)
                {
                    var state = await FindOutAsync(token, trace, cancel).ConfigureAwait(false);
                    if (state == SubmissionState.Accepted) await NoteAsync(trace, cancel).ConfigureAwait(false); else if (state == SubmissionState.NotFound) trace.Receipt = null;
                }
                if (trace.Stray && (trace.Sent != null || trace.Step != Step.HandedOver))
                {
                    // The sent copy keeps the id of its draft, and a list that lags behind may still call it one.
                    var (_, drafts) = await LookAsync(token, trace, cancel).ConfigureAwait(false);
                    var replies = await tree.EraseAsync([.. drafts.Where(d => d != trace.Sent?.Id)], cancel).ConfigureAwait(false);
                    if (clock.GetElapsedTime(trace.At) > Earlier && replies.All(r => r.Problem == null)) trace.Stray = false;
                }
            }
            finally { trace.Turn.Release(); }
        }
    }
}
