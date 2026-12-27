namespace Correspo.Shell;

/// <summary>
/// Says what a rule does in one sentence, exactly as the mailbox will apply it. Nothing of it is written anywhere: it is put together from the rule itself, whoever made it and wherever.
/// What Correspo has no word for is named as such, so the sentence never claims less than the rule does.
/// </summary>
static class RuleText
{
    const string Strange = "something Correspo doesn't know", Untold = "something the mail service doesn't describe";
    /// <param name="folder">A folder's name, or null when it no longer exists.</param>
    public static string Sentence(MailRule rule, Func<string, string?> folder)
    {
        var when = Conditions(rule.When); var then = Actions(rule.Then, folder);
        if (when.Count == 0 && rule.Unsure) when.Add("fits " + Untold);
        if (then.Count == 0 && rule.Unsure) then.Add("do " + Untold);
        string text = when.Count == 0 ? "For every message, " : $"When a message {Phrases.And(when)}, ";
        text += then.Count == 0 ? "do nothing yet" : Phrases.And(then);
        if (rule.Except is { } e && Conditions(e) is { Count: > 0 } except) text += $", except when it {Phrases.Or(except)}";
        return text + ".";
    }
    static string[] Each<T>(IEnumerable<T>? values, Func<T, string> says) => [.. (values ?? []).Select(says)];
    static string Any(RuleWords? words) => Phrases.Or(Each(words, Phrases.Quote));
    /// <summary>Without quotation marks, which stand for a part of a name.</summary>
    static string Any(RulePeople? people) => Phrases.Or(Names(people));
    static string All(RulePeople? people) => Phrases.And(Names(people));
    static string[] Names(RulePeople? people) => Each(people, p => Phrases.Isolate(p.Name.Length > 0 && !p.Name.Equals(p.Address, StringComparison.OrdinalIgnoreCase) ? p.Name : p.Address));
    static string Lower<T>(T value) => value!.ToString()!.ToLowerInvariant();

    public static List<string> Conditions(RuleConditions c)
    {
        var parts = new List<string>();
        void Add(bool on, string text) { if (on) parts.Add(text); }
        Add(c.From != null, $"is from {Any(c.From)}"); Add(c.FromPeople != null, $"is from {Any(c.FromPeople)}");
        Add(c.Anywhere != null, $"has {Any(c.Anywhere)} in the subject or the text");
        Add(c.SubjectContains != null, $"has {Any(c.SubjectContains)} in the subject"); Add(c.BodyContains != null, $"has {Any(c.BodyContains)} in the text");
        Add(c.SentTo != null, $"is sent to {Any(c.SentTo)}"); Add(c.SentToPeople != null, $"is sent to {Any(c.SentToPeople)}");
        Add(c.OnlyToMe, "is sent only to you");
        foreach (var (trait, says) in Traits) Add(c.Is.HasFlag(trait), says);
        Add(c.HasAttachment != null, c.HasAttachment == true ? "has an attachment" : "has no attachment");
        Add(c.Importance != null, $"is marked {Lower(c.Importance ?? default)} importance");
        Add(c.Sensitivity != null, c.Sensitivity is Sensitivity.Normal ? "isn't marked personal, private or confidential" : $"is marked {Lower(c.Sensitivity ?? default)}");
        Add(c.Category != null, $"is categorised as {Phrases.Or(Each(c.Category, Phrases.Isolate))}");
        Add(c.Size != null, c.Size switch { { AtLeast: { } least, AtMost: { } most } => $"is between {Size(least)} and {Size(most)}", { AtLeast: { } least } => $"is {Size(least)} or larger", { AtMost: { } most } => $"is {Size(most)} or smaller", _ => "" });
        Add(c.Requested != null, c.Requested == RuleRequest.Any ? "is flagged by its sender" : $"is flagged by its sender with {Phrases.Quote(Asked(c.Requested ?? default))}");
        Add(c.HeaderContains != null, $"has {Any(c.HeaderContains)} in its internet headers");
        Add(c.Unknown != null, "fits " + Strange);
        return parts;
    }
    static readonly (RuleTrait, string)[] Traits =
    [
        (RuleTrait.ToMe, "has you in To"), (RuleTrait.CcMe, "has you in Cc"), (RuleTrait.ToOrCcMe, "has you in To or Cc"), (RuleTrait.NotToMe, "isn't addressed to you"), (RuleTrait.Invitation, "is an invitation"), (RuleTrait.Answer, "is an answer to an invitation"),
        (RuleTrait.AutomaticReply, "is an automatic reply"), (RuleTrait.Forwarded, "was forwarded automatically"), (RuleTrait.DeliveryReport, "says that a message couldn't be delivered"), (RuleTrait.ReadReceipt, "is a read receipt"),
        (RuleTrait.Encrypted, "is encrypted"), (RuleTrait.Signed, "is digitally signed"), (RuleTrait.Protected, "has restricted permissions"), (RuleTrait.Voicemail, "is a voicemail"), (RuleTrait.ApprovalRequest, "is a request for approval")
    ];
    public static string Asked(RuleRequest request) => request switch
    {
        RuleRequest.Any => "Any request", RuleRequest.Call => "Call", RuleRequest.DoNotForward => "Do not forward", RuleRequest.FollowUp => "Follow up", RuleRequest.Fyi => "For your information", RuleRequest.Forward => "Forward",
        RuleRequest.NoResponseNecessary => "No response necessary", RuleRequest.Read => "Read", RuleRequest.Reply => "Reply", RuleRequest.ReplyToAll => "Reply to all", _ => "Review"
    };
    /// <summary>Exact, because the limit is. A rounded one would be a different rule.</summary>
    static string Size(int kilobytes) => kilobytes >= 1024 && kilobytes % 1024 == 0 ? $"{kilobytes / 1024:N0} MB" : $"{kilobytes:N0} KB";

    public static List<string> Actions(RuleActions a, Func<string, string?> folder)
    {
        string Name(string id) => folder(id) is { } n ? Phrases.Isolate(n) : "a folder that no longer exists";
        var parts = new List<string>();
        void Add(bool on, string text) { if (on) parts.Add(text); }
        Add(a.MoveTo != null, "move it to " + Name(a.MoveTo ?? "")); Add(a.CopyTo != null, "copy it to " + Name(a.CopyTo ?? ""));
        Add(a.Category != null, $"categorise it as {Phrases.And(Each(a.Category, Phrases.Isolate))}");
        Add(a.MarkRead, "mark it as read"); Add(a.Flag, "flag it"); Add(a.SetImportance != null, $"mark it as {Lower(a.SetImportance ?? default)} importance");
        parts.AddRange(Sending(a));
        Add(a.Delete, "delete it"); Add(a.Purge, "delete it for good"); Add(a.Unknown != null, "do " + Strange); Add(a.Stop, "stop checking later rules");
        return parts;
    }
    public static IEnumerable<string> Sending(RuleActions a)
    {
        if (a.ForwardTo != null) yield return "forward it to " + All(a.ForwardTo);
        if (a.ForwardAsFileTo != null) yield return "forward it as an attachment to " + All(a.ForwardAsFileTo);
        if (a.RedirectTo != null) yield return "redirect it to " + All(a.RedirectTo);
    }
    public static bool Broken(MailRule rule, Func<string, string?> folder) => new[] { rule.Then.MoveTo, rule.Then.CopyTo }.Any(f => f != null && folder(f) == null);
    /// <summary>Those outside the organisation who would get mail from this rule without anybody looking at it. Somebody without an ordinary address is known only inside it.</summary>
    public static IReadOnlyList<MailAddress> Outside(MailRule rule, MailAddress account) => [.. rule.Then.Outgoing.Where(p => p.Domain.Length > 0 && !Recall.Inside(p, account)).DistinctBy(p => p.Address.ToLowerInvariant())];
}
