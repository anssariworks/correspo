using System.Net;

namespace Correspo.Outgoing;

/// <summary>Turns the exact selected item into a new, unsaved draft. Nothing here looks a message up by subject or conversation.</summary>
/// <param name="company">Fills a company signature in for an account and the address it writes from. Null when that address has none.</param>
/// <param name="named">Puts the company's own name on a shared address, so that no person's name goes out with it.</param>
/// <param name="gap">Whether every paragraph is to be followed by a little space. Otherwise Enter goes to the next line, and twice leaves an empty one, as in Outlook.</param>
public sealed class ReplyPlanner(IMailbox mailbox, IDraftStore drafts, IMessageFormats formats, TimeProvider clock,
    Func<string, Account, MailAddress, CancellationToken, Task<Signature?>>? company = null, Func<MailAddress, MailAddress>? named = null, Func<bool>? gap = null) : IReplyPlanner
{
    internal const int MostReferences = 40;
    const int LongestReference = 900; // A header line may hold 998 characters.

    public async Task<Draft> PlanAsync(ComposeMode mode, MessageHeader? source, Account account, Identity? from, string? signatureId, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(account);
        var now = clock.GetUtcNow();
        var empty = new Draft { Id = Guid.NewGuid(), Account = account.Id, From = account.Address, Mode = mode, Created = now, Updated = now };
        if (mode == ComposeMode.New)
        {
            var fresh = from ?? DefaultIdentity(account);
            var own = await SignatureAsync(account, fresh.Address, signatureId, cancel).ConfigureAwait(false);
            return empty with
            {
                From = Named(fresh.Address), SharedMailbox = fresh.SharedMailbox, Html = Opening(false) + Apart(own.Html, false), Attachments = own.Images, SignatureId = own.Id, Sealed = own.Sealed, Problem = own.Problem
            };
        }

        if (source == null) throw new MailException(MailError.Invalid, "Select the message to answer or forward first.");
        if (source.Draft || source.Key.IsLocalDraft) throw new MailException(MailError.Invalid, $"This message hasn't been sent yet, so it can't be {(mode == ComposeMode.Resend ? "sent again" : "answered or forwarded")}.");
        if (mode == ComposeMode.Resend && !IsMine(source, account)) throw new MailException(MailError.Invalid, "Only messages you sent can be sent again.");
        if (mode == ComposeMode.Resend && source.Kind != ItemKind.Mail) throw new MailException(MailError.Invalid, "Invitations and answers to them can't be sent again. Update the meeting instead.");
        var content = await mailbox.ContentAsync(source.Key, cancel).ConfigureAwait(false);
        if (content.Key != source.Key) throw new MailException(MailError.Conflict, "The message changed while it was being opened. Try again.");

        var identity = from ?? ReceivingIdentity(source, account);
        if (mode == ComposeMode.Resend) return await AgainAsync(empty, source, content, identity, cancel).ConfigureAwait(false);
        var quote = formats.Quote(source with { Bcc = [] }, content);
        var signature = await SignatureAsync(account, identity.Address, signatureId, cancel).ConfigureAwait(false);
        var (carried, problem) = await CarryAsync(mode, source.Key, content, quote, cancel).ConfigureAwait(false);
        var people = mode == ComposeMode.Forward ? new People() : Answer(source, account, identity, everyone: mode == ComposeMode.ReplyAll);
        bool rightToLeft = Markup.RightToLeft(content.Html, content.Text, source.Preview, source.Subject);
        return empty with
        {
            From = Named(identity.Address), SharedMailbox = identity.SharedMailbox, Source = source.Key,
            InReplyTo = mode == ComposeMode.Forward || !IsReference(source.InternetMessageId) ? null : source.InternetMessageId,
            References = Chain(source), To = people.To, Cc = people.Cc, UnresolvedTo = people.Unresolved(people.To), UnresolvedCc = people.Unresolved(people.Cc),
            Subject = Subjects.For(mode, source.Subject), Html = Opening(rightToLeft) + (signature.Html.Length > 0 ? Apart(signature.Html, rightToLeft) : Line(rightToLeft)) + quote,
            Attachments = [.. signature.Images, .. carried], Sensitivity = source.Sensitivity, SignatureId = signature.Id, Sealed = signature.Sealed, Problem = problem ?? signature.Problem
        };
    }

    /// <summary>The same message once more, as a new one: nothing links it to the first, no quote and no signature is added, and it can be changed like any other draft.</summary>
    async Task<Draft> AgainAsync(Draft empty, MessageHeader source, MessageContent content, Identity identity, CancellationToken cancel)
    {
        string body = formats.EditableHtml(content);
        var (files, _) = await CarryAsync(ComposeMode.Resend, source.Key, content, body, cancel).ConfigureAwait(false);
        var people = new People();
        foreach (var (role, given) in new[] { (people.To, source.To), (people.Cc, source.Cc), (people.Bcc, source.Bcc) }) people.Add(role, given, _ => false);
        return empty with
        {
            From = Named(identity.Address), SharedMailbox = identity.SharedMailbox, To = people.To, Cc = people.Cc, Bcc = people.Bcc,
            UnresolvedTo = people.Unresolved(people.To), UnresolvedCc = people.Unresolved(people.Cc), UnresolvedBcc = people.Unresolved(people.Bcc),
            Subject = Subjects.For(ComposeMode.Resend, source.Subject), Html = body, Format = content.Native == BodyFormat.PlainText ? BodyFormat.PlainText : BodyFormat.Html,
            Attachments = files, Importance = source.Importance, Sensitivity = source.Sensitivity,
            Problem = content.Problem == null ? null : "Part of the sent message couldn't be read. Check that nothing is missing before you send it again."
        };
    }

    /// <summary>A draft that lies in the mailbox, as one that can be written on here. It is read afresh, because what this PC keeps of it may be older.</summary>
    /// <param name="before">The same draft as this PC had it. What the mailbox doesn't keep is taken from there.</param>
    internal async Task<Draft> ContinueAsync(MessageHeader source, Account account, Draft? before, CancellationToken cancel)
    {
        var raw = await mailbox.Provider.ContentAsync(source.Key, cancel).ConfigureAwait(false); var content = formats.Read(source.Key, raw) with { Key = source.Key };
        string body = formats.EditableHtml(content); var known = account.Identities.FirstOrDefault(i => i.Address.Same(source.From.Address)); var identity = known ?? DefaultIdentity(account);
        // It would go out under another name than the one it was begun with, and nobody would notice.
        string? stranger = known == null && source.From.Address.Contains('@') && !account.IsSelf(source.From.Address) ? $"This draft was begun from {source.From.Address}, which isn't set up in Correspo. From here it would be sent from {identity.Address.Address}." : null;
        var (files, _) = await CarryAsync(ComposeMode.Resend, source.Key, content, body, cancel, async id => formats.Attachment(raw, id) ?? await mailbox.Provider.AttachmentAsync(source.Key, id, cancel).ConfigureAwait(false)).ConfigureAwait(false);
        var people = new People();
        foreach (var (role, given) in new[] { (people.To, source.To), (people.Cc, source.Cc), (people.Bcc, source.Bcc) }) people.Add(role, given, _ => false);
        static string Both(string? mine, string theirs) => string.Join("; ", new[] { mine ?? "", theirs }.Where(t => t.Trim().Length > 0).Distinct());
        // Another program may drop the name of the signature and keep the class. Without either, nobody can take the signature out again when the sender changes, so its writer has to know.
        if (SignatureIn(body) == null && before?.SignatureId is { } mine) body = System.Text.RegularExpressions.Regex.Replace(body, "<div(?=[^>]*\\sclass=\"[^\"]*correspo-signature)", $"<div data-signature=\"{WebUtility.HtmlEncode(mine).Replace("$", "$$")}\"");
        string? mark = SignatureIn(body), signature = CompanySignature.Behind(mark) ?? mark; bool lost = signature == null && before?.SignatureId != null; SealedSignature? company = mark?.StartsWith(CompanySignature.Prefix, StringComparison.Ordinal) != true ? null
            : before?.SignatureId == signature && before.Sealed is { } kept ? kept : (await SignatureAsync(account, identity.Address, signature, cancel).ConfigureAwait(false)).Sealed;
        var now = clock.GetUtcNow();
        return new Draft
        {
            Id = before?.Id ?? Guid.NewGuid(), Revision = before?.Revision ?? 0, Created = before?.Created ?? now, Updated = now, Account = account.Id, From = Named(identity.Address), SharedMailbox = identity.SharedMailbox,
            Mode = before?.Mode ?? (source.InReplyTo is { Length: > 0 } ? ComposeMode.Reply : ComposeMode.New), Source = before?.Source,
            InReplyTo = source.InReplyTo is { Length: > 0 } parent ? parent : before?.InReplyTo, References = source.References.Count > 0 ? source.References : before?.References ?? [],
            To = people.To, Cc = people.Cc, Bcc = people.Bcc, UnresolvedTo = Both(before?.UnresolvedTo, people.Unresolved(people.To)), UnresolvedCc = Both(before?.UnresolvedCc, people.Unresolved(people.Cc)), UnresolvedBcc = Both(before?.UnresolvedBcc, people.Unresolved(people.Bcc)),
            Subject = source.Subject, Html = body.Trim().Length > 0 ? body : Opening(false), Format = content.Native == BodyFormat.PlainText ? BodyFormat.PlainText : BodyFormat.Html, Attachments = files, Missing = [.. (before?.Missing ?? []).Where(n => files.All(f => !f.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))],
            Importance = source.Importance, Sensitivity = source.Sensitivity, ReadReceipt = before?.ReadReceipt == true, DeliveryReceipt = before?.DeliveryReceipt == true, DeferUntil = before?.DeferUntil, SignatureId = signature, Sealed = company,
            Problem = content.Problem != null ? "Part of this draft couldn't be read. Check that nothing is missing before you send it." : lost ? "Another program changed the signature in this draft. Check it before you send, above all if you send from another address." : stranger
        };
    }
    static string? SignatureIn(string html) => System.Text.RegularExpressions.Regex.Match(html[..Markup.EndOfOwnText(html)], "<div[^>]*\\sdata-signature=\"([^\"]*)\"") is { Success: true } mark && WebUtility.HtmlDecode(mark.Groups[1].Value) is { Length: > 0 } id ? id : null;

    MailAddress Named(MailAddress from) => named?.Invoke(from) ?? from;
    /// <summary>An empty line above the signature and one below it, so it touches neither the text nor the message under it. Without a signature a single one keeps those two apart.</summary>
    static string Apart(string signature, bool rightToLeft) => signature.Length == 0 ? "" : Line(rightToLeft) + signature + Line(rightToLeft);
    /// <summary>What is written begins here, and every further paragraph takes after this one. A p would bring the browser's own space above and below it, which nobody asked for and no tool showed.</summary>
    string Opening(bool rightToLeft) => Line(rightToLeft, gap?.Invoke() == true ? " style=\"margin-bottom:8pt\"" : "");
    static string Line(bool rightToLeft, string style = "") => $"<div{(rightToLeft ? " dir=\"rtl\"" : "")}{style}><br></div>";

    /// <summary>The address a message starts from unless the caller names one.</summary>
    public static Identity Sender(ComposeMode mode, MessageHeader? source, Account account) => mode == ComposeMode.New || source == null ? DefaultIdentity(account) : ReceivingIdentity(source, account);

    static Identity DefaultIdentity(Account account) =>
        account.Identities.FirstOrDefault(i => i.Default) ?? account.Identities.FirstOrDefault(i => i.Address.Same(account.Address.Address)) ?? new Identity(account.Address, true);

    /// <summary>The alias or shared mailbox the message was addressed to, or the identity it was sent from when it is mine.
    /// A message that reached me through Bcc or a list names no identity of mine, so the default one answers.</summary>
    static Identity ReceivingIdentity(MessageHeader source, Account account)
    {
        Identity? Match(IEnumerable<MailAddress> people)
        {
            var mine = people.SelectMany(p => account.Identities.Where(i => i.Address.Same(p.Address))).ToArray();
            return mine.FirstOrDefault(i => i.Default) ?? mine.FirstOrDefault();
        }
        return (IsMine(source, account) ? Match([source.From]) : null) ?? Match(source.To) ?? Match(source.Cc) ?? DefaultIdentity(account);
    }

    static bool IsMine(MessageHeader source, Account account) => source.Outgoing || account.IsSelf(source.From.Address);

    /// <summary>Recipients in their roles. A person appears once, in the first role they were given.</summary>
    sealed class People
    {
        readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<IReadOnlyList<MailAddress>, List<string>> nameless = new(ReferenceEqualityComparer.Instance);
        public List<MailAddress> To { get; } = [];
        public List<MailAddress> Cc { get; } = [];
        public List<MailAddress> Bcc { get; } = [];

        public void Add(List<MailAddress> role, IEnumerable<MailAddress> people, Func<string, bool> except)
        {
            foreach (var p in people)
                if (!string.IsNullOrWhiteSpace(p.Address)) { if (!except(p.Address) && seen.Add(p.Address.Trim())) role.Add(p with { Address = p.Address.Trim() }); }
                else if (!string.IsNullOrWhiteSpace(p.Name) && !p.Name.StartsWith("undisclosed", StringComparison.OrdinalIgnoreCase))
                    (nameless.TryGetValue(role, out var names) ? names : nameless[role] = []).Add(p.Name.Trim());
        }

        /// <summary>People known only by name can't receive mail. They stay visible for the user to resolve and are never dropped silently.</summary>
        public string Unresolved(IReadOnlyList<MailAddress> role) => nameless.TryGetValue(role, out var names) ? string.Join("; ", names) : "";
        public bool Nobody => To.Count + Cc.Count + nameless.Count == 0;
    }

    static People Answer(MessageHeader source, Account account, Identity identity, bool everyone)
    {
        // Answering my own message continues it with the people I wrote to, as Outlook does.
        bool mine = IsMine(source, account);
        IReadOnlyList<MailAddress> replyTo = [.. source.ReplyTo.Where(a => !string.IsNullOrWhiteSpace(a.Address))];
        var target = mine ? source.To : replyTo.Count > 0 ? replyTo : [source.From];
        bool Self(string address) => account.IsSelf(address) || identity.Address.Same(address);

        var people = new People();
        people.Add(people.To, target, a => (mine || everyone) && Self(a));
        if (everyone)
        {
            people.Add(people.To, source.To, Self);
            people.Add(people.Cc, source.Cc, Self);
        }
        // A note to myself has nobody else to go to.
        if (people.Nobody) people.Add(people.To, target, _ => false);
        return people;
    }

    static bool IsReference(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= LongestReference && !id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    /// <summary>Oldest first, ending with the message being answered. Long chains keep their root and the most recent links.</summary>
    static IReadOnlyList<string> Chain(MessageHeader source)
    {
        var earlier = source.References.Count > 0 ? source.References : source.InReplyTo is { } parent ? [parent] : [];
        // Mail systems store ids with or without their brackets.
        var chain = earlier.Where(IsReference).DistinctBy(Markup.BareId).Where(id => Markup.BareId(id) != Markup.BareId(source.InternetMessageId)).ToList();
        if (IsReference(source.InternetMessageId)) chain.Add(source.InternetMessageId);
        if (chain.Count > MostReferences) chain.RemoveRange(1, chain.Count - MostReferences);
        return chain;
    }

    /// <summary>Copies what the new message must carry out of the original, so later changes to the original can't affect it.</summary>
    async Task<(List<DraftAttachment> Files, string? Problem)> CarryAsync(ComposeMode mode, MessageKey key, MessageContent content, string quote, CancellationToken cancel, Func<string, Task<byte[]>>? read = null)
    {
        var shown = Markup.ContentIds(quote); var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool whole = mode is ComposeMode.Forward or ComposeMode.Resend;
        var files = new List<DraftAttachment>();
        string? problem = null;
        foreach (var info in content.Attachments)
        {
            // An image counts as inline only while the quote shows it. Otherwise nobody would see that it's there.
            // The id gets the quote's capitals. The text itself may still spell it with escapes such as %40.
            string? shownAs = null;
            bool inline = info.Drawable && shown.TryGetValue(Markup.BareId(info.ContentId), out shownAs) && placed.Add(shownAs);
            // What Correspo takes for a leftover may be more than that, so whoever passes the email on passes it on. A draft that is only opened again gets no file it didn't show before.
            if (!inline && (!whole || info.Leftover && read != null)) continue;
            if (info.Kind == AttachmentKind.CloudLink && !string.IsNullOrWhiteSpace(info.Url))
            {
                files.Add(new DraftAttachment(Guid.NewGuid().ToString("N"), FileNames.Clean(info.Name), info.ContentType, info.Size, "", Kind: info.Kind, Url: info.Url));
                continue;
            }
            try
            {
                var bytes = await (read?.Invoke(info.Id) ?? mailbox.AttachmentAsync(key, info.Id, cancel)).ConfigureAwait(false);
                var stored = await drafts.AttachBytesAsync(info.Name, info.ContentType, bytes, inline, inline ? shownAs : null, cancel).ConfigureAwait(false);
                files.Add(stored with { Kind = info.Kind == AttachmentKind.CloudLink ? AttachmentKind.File : info.Kind });
            }
            catch (MailException) when (!whole)
            {
                // A missing picture in the history shouldn't stop an answer. A missing file does stop a forward, or the same message sent again.
                problem = "A picture in the quoted message couldn't be loaded and will be missing.";
            }
        }
        return (files, problem);
    }

    /// <summary>Images get content ids of their own, because an earlier message of mine in the quote may carry the same signature.</summary>
    async Task<(string Html, IReadOnlyList<DraftAttachment> Images, string? Id, SealedSignature? Sealed, string? Problem)> SignatureAsync(Account account, MailAddress from, string? id, CancellationToken cancel)
    {
        if (id == null || account.ServiceSignature) return ("", [], null, null, null);
        if (id.StartsWith(CompanySignature.Prefix, StringComparison.Ordinal))
        {
            // The choice stays with the draft even where this address has no signature, because another From address may have one.
            Signature? filled = null; string? why = null;
            try { if (company != null) filled = await company(id, account, from, cancel).ConfigureAwait(false); }
            catch (MailException ex) { why = ex.Message; }
            if (filled is not { Sealed: null } changed) return (filled?.Sealed is { } text ? Above(filled) + Marked(id, formats.Sanitise(text.Html)) : "", [], id, filled?.Sealed, why);
            var (own, pictures) = Fresh(changed); return (Above(changed) + Marked(changed.Id, own), pictures, id, null, null);
        }
        var signature = (await drafts.SignaturesAsync(cancel).ConfigureAwait(false)).FirstOrDefault(s => s.Id == id);
        if (signature == null) return ("", [], null, null, null);
        var (html, images) = Fresh(signature); return (Marked(id, html), images, id, null, null);
    }
    /// <summary>The line above a signature. It is known by its class, so that it can go with the signature as long as nobody has changed it.
    /// An empty line follows it that is a line of its own: a signature is mostly a table, and Outlook gives no heed to room around one.</summary>
    static string Above(Signature s) => s.Above.Trim().Length == 0 ? "" : $"<div class=\"correspo-closing\"><div>{WebUtility.HtmlEncode(s.Above.Trim())}</div><div><br></div></div>";
    static (string Html, IReadOnlyList<DraftAttachment> Images) Fresh(Signature signature)
    {
        var shown = Markup.ContentIds(signature.Html);
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var images = new List<DraftAttachment>();
        foreach (var image in signature.Images)
        {
            var old = Markup.BareId(image.ContentId);
            var unique = $"{Guid.NewGuid():N}@signature.correspo.invalid";
            if (shown.Contains(old) && renamed.TryAdd(old, unique)) images.Add(image with { Id = Guid.NewGuid().ToString("N"), Inline = true, ContentId = unique });
        }
        return (Markup.ReplaceContentIds(signature.Html, renamed), images);
    }
    static string Marked(string id, string html) => $"<div class=\"correspo-signature\" data-signature=\"{WebUtility.HtmlEncode(id)}\">{html}</div>";
}
