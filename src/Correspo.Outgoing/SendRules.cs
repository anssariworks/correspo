using System.Text.RegularExpressions;

namespace Correspo.Outgoing;

/// <summary>What stops a message from going out, and what is worth a second look first.</summary>
sealed class SendRules(Func<ProviderInfo> provider, IStoredFiles? files, IMessageFormats formats)
{
    /// <summary>The largest message Microsoft 365 accepts, measured after encoding.</summary>
    public const long MessageLimit = 150L << 20, UsualLimit = 35L << 20;
    const RegexOptions Safe = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.ExplicitCapture;

    /// <summary>One plain address on a dotted domain. International names are fine. Invisible characters are not.</summary>
    static readonly Regex Address = new(@"^[^\s@<>(),;:\\""\[\]\p{C}]+@([\p{L}\p{M}\p{N}]([\p{L}\p{M}\p{N}-]*[\p{L}\p{M}\p{N}])?\.)+[\p{L}\p{M}\p{N}-]*[\p{L}\p{M}\p{N}]\z", Safe);
    static readonly Regex AnyAddress = new(@"[^\s@<>(),;:\\""\[\]\p{C}]+@(?<domain>([\p{L}\p{M}\p{N}-]+\.)+[\p{L}\p{M}\p{N}-]+)", Safe);
    static readonly Regex Mention = new(@"\b(attach(ed|ing|ments?)?|enclosed)\b|(^|[^\p{L}])([وفبكل]{0,2}(ال|لل)?مرفق\p{L}{0,4}|[وفس]{0,2}[انيت]رفق\p{L}{0,4}|طيه)([^\p{L}]|$)", Safe);
    static readonly Regex QuotedPeople = new(@"\b(From|من)\s*:(?<people>.*?)(Subject|الموضوع)\s*:", Safe | RegexOptions.Singleline);

    public static bool IsAddress(string? address) => address is { Length: > 0 and <= 254 } && !address.Contains("..", StringComparison.Ordinal)
        && address[0] != '.' && !address.Contains(".@", StringComparison.Ordinal) && address.IndexOf('@') <= 64 && Address.IsMatch(address);

    public string? CannotSend => provider() is var info && info.Can(Capability.Send) ? null
        : info.Limitation ?? (info.Live ? "This mailbox is connected for reading only, so nothing can be sent from it." : "This mailbox can't send messages.");

    /// <summary>Everything that can be decided from the draft alone, without asking the mail service.</summary>
    public IEnumerable<string> Blockers(Draft draft)
    {
        if (CannotSend is { } reason) yield return reason;
        if (draft.To.Count + draft.Cc.Count + draft.Bcc.Count == 0) yield return "Add at least one recipient.";
        foreach (var (box, text) in new[] { ("To", draft.UnresolvedTo), ("Cc", draft.UnresolvedCc), ("Bcc", draft.UnresolvedBcc) })
            if (!string.IsNullOrWhiteSpace(text)) yield return $"“{Short(text)}” in the {box} box isn't an email address yet. Complete or remove it.";
        foreach (var person in Everyone(draft))
            if (!IsAddress(person.Address)) yield return $"“{Short(person.ToString())}” isn't a valid email address.";
        if (!IsAddress(draft.From.Address)) yield return "The From address isn't valid. Choose another one.";
        if (files != null)
            foreach (var a in Travelling(draft))
                if (a.Kind != AttachmentKind.CloudLink && !files.Has(a)) yield return $"The stored copy of “{Short(a.Name)}” is missing. Remove it and attach the file again.";
        foreach (var a in draft.Attachments)
            if (a.Kind == AttachmentKind.CloudLink && !(Uri.TryCreate(a.Url?.Trim(), UriKind.Absolute, out var link) && link.Scheme is "http" or "https")) yield return $"The link to “{Short(a.Name)}” can't be opened by anyone, so it would arrive as nothing. Remove it, or attach the file itself.";
        if (EncodedSize(draft) > MessageLimit)
            yield return $"This message is too large. Everything in it can come to about {MessageLimit * 3 / 4 >> 20} MB. Remove an attachment or share a link instead.";
    }

    public SendCheck Check(Draft draft, Account account)
    {
        var blockers = Blockers(draft).ToList();
        if (Sender(draft, account) is { } wrong) blockers.Add(wrong);

        var warnings = new List<string>();
        var (written, quoted) = Markup.Split(draft.Html);
        if (string.IsNullOrWhiteSpace(draft.Subject)) warnings.Add("This message has no subject.");
        if (!draft.Attachments.Any(a => !a.Inline) && Mention.IsMatch(SearchText(formats.PlainText(written))))
            warnings.Add("You mention an attachment, but nothing is attached.");

        if (EncodedSize(draft) is > UsualLimit and var size)
            warnings.Add($"This message is about {size / (1 << 20):N0} MB. Many mail services refuse anything over {UsualLimit >> 20} MB, so a link may be safer.");

        var home = account.Identities.Select(i => i.Address.Domain).Append(account.Address.Domain).Where(d => d.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var outside = Everyone(draft).Where(p => p.Domain.Length > 0 && !home.Contains(p.Domain)).DistinctBy(p => p.Address, StringComparer.OrdinalIgnoreCase).ToArray();
        if (outside.Length > 0)
        {
            var who = Short(outside[0].Display) + (outside.Length > 1 ? $" and {outside.Length - 1} more" : "");
            if (draft.Sensitivity == Sensitivity.Confidential && Everyone(draft).Any(p => home.Contains(p.Domain)))
                warnings.Add($"This message is marked confidential and goes to colleagues as well as people outside your organisation: {who}.");
            if (quoted.Length > 0 && QuotedPeople.Match(formats.PlainText(quoted)) is { Success: true } header
                && AnyAddress.Matches(header.Groups["people"].Value) is { Count: > 0 } people && people.All(m => home.Contains(m.Groups["domain"].Value)))
                warnings.Add($"The quoted message was only between people in your organisation. It would now reach {who}.");
        }
        return new SendCheck(blockers, warnings);
    }

    public static string? Sender(Draft draft, Account account) =>
        draft.Account == account.Id && account.IsSelf(draft.From.Address) ? null : "The From address doesn't belong to this account. Choose another one.";

    public static IEnumerable<MailAddress> Everyone(Draft draft) => draft.To.Concat(draft.Cc).Concat(draft.Bcc);

    /// <summary>Base64 with its line breaks turns 57 bytes into 78. Text is counted the same way, which errs on the safe side.</summary>
    static double EncodedSize(Draft draft) =>
        (Travelling(draft).Where(a => a.Kind != AttachmentKind.CloudLink).Sum(a => (double)a.Size) + System.Text.Encoding.UTF8.GetByteCount(draft.Html)) * 78 / 57;

    /// <summary>A picture deleted from the text stays with the draft for Undo, but the message leaves without it.</summary>
    internal static IEnumerable<DraftAttachment> Travelling(Draft draft)
    {
        var shown = Markup.ContentIds(draft.Html);
        return draft.Attachments.Where(a => !a.Inline || Markup.BareId(a.ContentId) is not { Length: > 0 } id || shown.Contains(id));
    }

    /// <summary>Vowel marks, joiners and hamza forms vary between writers, so they don't count when looking for a word.</summary>
    static string SearchText(string text) => string.Concat(text.Where(c => c is not (>= '\u064B' and <= '\u0652' or '\u0640' or '\u0670' or >= '\u200B' and <= '\u200F'))
        .Select(c => c is 'أ' or 'إ' or 'آ' ? 'ا' : c));

    static string Short(string text)
    {
        text = text.Trim();
        return text.Length <= 80 ? text : text[..(char.IsHighSurrogate(text[78]) ? 78 : 79)] + "…";
    }
}
