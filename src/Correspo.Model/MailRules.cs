using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Correspo;

/// <summary>The values inside one part of a rule. In a condition any one of them is enough. Two lists with the same values are equal, so rules can be compared.</summary>
public abstract class Several<T>(IEnumerable<T> values) : IReadOnlyList<T>
{
    readonly T[] all = [.. values];
    public int Count => all.Length;
    public T this[int index] => all[index];
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)all).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => all.GetEnumerator();
    public override bool Equals(object? other) => other is Several<T> o && all.AsSpan().SequenceEqual(o.all);
    public override int GetHashCode() { var hash = new HashCode(); foreach (var v in all) hash.Add(v); return hash.ToHashCode(); }
    public override string ToString() => string.Join(" or ", all);
}

/// <summary>Words to look for, or categories.</summary>
[JsonConverter(typeof(Reader))]
public sealed class RuleWords(IEnumerable<string> values) : Several<string>(values)
{
    /// <summary>Null for an empty list: a part without a value isn't part of the rule.</summary>
    public static RuleWords? Of(IEnumerable<string>? values) => values?.ToArray() is { Length: > 0 } some ? new(some) : null;
    public static implicit operator RuleWords?(string? one) => one == null ? null : new([one]);
    public static bool operator ==(RuleWords? a, RuleWords? b) => Equals(a, b);
    public static bool operator !=(RuleWords? a, RuleWords? b) => !Equals(a, b);
    public override bool Equals(object? other) => base.Equals(other);
    public override int GetHashCode() => base.GetHashCode();

    /// <summary>Rules kept before 0.8 hold one text where a list stands now.</summary>
    sealed class Reader : JsonConverter<RuleWords>
    {
        public override RuleWords Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions options) => new(r.TokenType == JsonTokenType.String ? [r.GetString()!] : JsonSerializer.Deserialize<string[]>(ref r, options)!);
        public override void Write(Utf8JsonWriter w, RuleWords value, JsonSerializerOptions options) => JsonSerializer.Serialize(w, value.ToArray(), options);
    }
}

/// <summary>People by their exact addresses. A part of a name or address is <see cref="RuleWords"/>: Exchange keeps the two apart, and they find different mail.</summary>
[JsonConverter(typeof(Reader))]
public sealed class RulePeople(IEnumerable<MailAddress> values) : Several<MailAddress>(values)
{
    public static RulePeople? Of(IEnumerable<MailAddress>? values) => values?.ToArray() is { Length: > 0 } some ? new(some) : null;
    public static implicit operator RulePeople?(string? address) => address == null ? null : new([new("", address)]);
    public static bool operator ==(RulePeople? a, RulePeople? b) => Equals(a, b);
    public static bool operator !=(RulePeople? a, RulePeople? b) => !Equals(a, b);
    public override bool Equals(object? other) => base.Equals(other);
    public override int GetHashCode() => base.GetHashCode();

    sealed class Reader : JsonConverter<RulePeople>
    {
        public override RulePeople Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions options) => new(r.TokenType == JsonTokenType.String ? [new("", r.GetString()!)] : JsonSerializer.Deserialize<MailAddress[]>(ref r, options)!);
        public override void Write(Utf8JsonWriter w, RulePeople value, JsonSerializerOptions options) => JsonSerializer.Serialize(w, value.ToArray(), options);
    }
}

/// <summary>What else can be true of a message. A rule may ask for several, and each is a condition of its own.</summary>
[Flags]
public enum RuleTrait
{
    None = 0, ToMe = 1, CcMe = 2, ToOrCcMe = 4, NotToMe = 8, Invitation = 16, Answer = 32, ReadReceipt = 64,
    AutomaticReply = 128, Forwarded = 256, DeliveryReport = 512, Encrypted = 1024, Signed = 2048, Voicemail = 4096, ApprovalRequest = 8192, Protected = 16384,
    /// <summary>Those a <see cref="MessageHeader"/> answers. The others take the message itself.</summary>
    Plain = ToMe | CcMe | ToOrCcMe | NotToMe | Invitation | Answer | ReadReceipt
}
/// <summary>What the sender asked for with the flag Outlook puts on a message for its recipients.</summary>
public enum RuleRequest { Any, Call, DoNotForward, FollowUp, Fyi, Forward, NoResponseNecessary, Read, Reply, ReplyToAll, Review }
/// <summary>In kilobytes, both ends included.</summary>
public sealed record RuleSize(int? AtLeast, int? AtMost);

/// <summary>
/// As conditions all of these have to be true, as exceptions any one of them keeps the rule away. That is how Exchange has it, and every service here does the same.
/// </summary>
/// <param name="From">A part of the sender's name or address.</param>
/// <param name="SentTo">A part of a name or address in To or Cc.</param>
public sealed record RuleConditions(RuleWords? From = null, RuleWords? SubjectContains = null, RuleWords? BodyContains = null, RuleWords? SentTo = null,
    bool? HasAttachment = null, Importance? Importance = null, bool OnlyToMe = false)
{
    public RulePeople? FromPeople { get; init; }
    public RulePeople? SentToPeople { get; init; }
    /// <summary>In the subject or in the text.</summary>
    public RuleWords? Anywhere { get; init; }
    public RuleWords? HeaderContains { get; init; }
    public RuleWords? Category { get; init; }
    public Sensitivity? Sensitivity { get; init; }
    public RuleSize? Size { get; init; }
    public RuleTrait Is { get; init; }
    public RuleRequest? Requested { get; init; }
    /// <summary>What the service has here and Correspo has no word for, exactly as it came. It goes back unread, so nothing of the rule is lost.</summary>
    public string? Unknown { get; init; }
    public bool Nothing => this == new RuleConditions();
}

/// <param name="Delete">To Deleted Items. <see cref="Purge"/> deletes for good.</param>
/// <param name="Category">All of them are given.</param>
/// <param name="ForwardTo">Everybody here gets the message, as with the two other ways of sending it on.</param>
public sealed record RuleActions(string? MoveTo = null, string? CopyTo = null, bool MarkRead = false, bool Flag = false, bool Delete = false,
    RuleWords? Category = null, RulePeople? ForwardTo = null, bool Stop = false)
{
    public RulePeople? ForwardAsFileTo { get; init; }
    /// <summary>The message goes on as it is, still from its first sender.</summary>
    public RulePeople? RedirectTo { get; init; }
    public Importance? SetImportance { get; init; }
    public bool Purge { get; init; }
    /// <inheritdoc cref="RuleConditions.Unknown"/>
    public string? Unknown { get; init; }
    public bool Nothing => this == new RuleActions();
    public IEnumerable<MailAddress> Outgoing => new[] { ForwardTo, ForwardAsFileTo, RedirectTo }.OfType<RulePeople>().SelectMany(p => p);
}

public sealed record MailRule(string Id, string Name, bool Enabled, int Order, RuleConditions When, RuleConditions? Except, RuleActions Then)
{
    /// <summary>Why what the rule asks and does can't be changed here, as a sentence. It can still be renamed, moved, switched and deleted, unless it is <see cref="Fixed"/>.</summary>
    public string? Obstacle { get; init; }
    /// <summary>The service lets no other program change or delete it.</summary>
    public bool Fixed { get; init; }
    /// <summary>The service itself says that something is wrong with the rule.</summary>
    public bool Faulty { get; init; }
    /// <summary>The service may not have told everything, so what seems to be missing must not be taken for absent.</summary>
    public bool Unsure => Fixed || Faulty;
}

public interface IMailRules
{
    Task<IReadOnlyList<MailRule>> RulesAsync(string account, CancellationToken cancel);
    /// <param name="opened">The rule as it was when the person began to change it. Only what differs is stored, see <see cref="FieldChanges"/>.</param>
    Task<MailRule> SaveRuleAsync(string account, MailRule rule, CancellationToken cancel, MailRule? opened = null);
    Task DeleteRuleAsync(string account, string id, CancellationToken cancel);
    /// <summary>Whether a rule can flag a message, and whether it can ask that a message has no attachment. What a service can't do isn't offered.</summary>
    bool Flags => true;
    bool SeesNoFiles => true;
}

/// <summary>Everything a rule may be asked about one message. Null stands for what isn't known here.</summary>
/// <param name="Text">The readable text. Asked for last, because reading it takes the longest.</param>
/// <param name="Mine">Whether an address belongs to the mailbox.</param>
public sealed record RuleSubject(MessageHeader Header, Func<string?> Text, Func<string, bool> Mine)
{
    public string? InternetHeaders { get; init; }
    /// <summary>The traits outside <see cref="RuleTrait.Plain"/>.</summary>
    public RuleTrait? Others { get; init; }
    public RuleRequest? Requested { get; init; }
}

/// <summary>The one place that decides whether a rule fits a message.</summary>
public static class RuleMatch
{
    /// <summary>Null when it can't be told from what is known. Nobody may take that for a yes.</summary>
    public static bool? Fits(MailRule rule, RuleSubject m)
    {
        bool unsure = false;
        foreach (var part in Parts(rule.When, m)) if (part == false) return false; else unsure |= part == null;
        if (rule.Except is { } except) foreach (var part in Parts(except, m)) if (part == true) return false; else unsure |= part == null;
        return unsure ? null : true;
    }

    static IEnumerable<bool?> Parts(RuleConditions c, RuleSubject m)
    {
        var h = m.Header; MailAddress[] to = [.. h.To, .. h.Cc], from = h.Sender is { } sender ? [h.From, sender] : [h.From];
        if (c.From != null) yield return Named(from, c.From);
        if (c.FromPeople != null) yield return c.FromPeople.Any(p => from.Any(f => f.Same(p.Address)));
        if (c.SentTo != null) yield return Named(to, c.SentTo);
        if (c.SentToPeople != null) yield return c.SentToPeople.Any(p => to.Any(t => t.Same(p.Address)));
        if (c.SubjectContains != null) yield return Has(h.Subject, c.SubjectContains);
        if (c.HasAttachment != null) yield return h.AttachmentNames.Count > 0 == c.HasAttachment;
        if (c.Importance != null) yield return h.Importance == c.Importance;
        if (c.Sensitivity != null) yield return h.Sensitivity == c.Sensitivity;
        if (c.Category != null) yield return c.Category.Any(x => h.Categories.Contains(x.Trim(), StringComparer.CurrentCultureIgnoreCase));
        if (c.Size is { } size) yield return h.Size == 0 ? null : (size.AtLeast is not { } least || h.Size >= least * 1024L) && (size.AtMost is not { } most || h.Size <= most * 1024L);
        if (c.OnlyToMe) yield return h.To is [var only] && h.Cc.Count == 0 && m.Mine(only.Address);
        foreach (var trait in Enum.GetValues<RuleTrait>())
            if (trait is not (RuleTrait.None or RuleTrait.Plain) && c.Is.HasFlag(trait)) yield return trait switch
            {
                RuleTrait.ToMe => h.To.Any(p => m.Mine(p.Address)), RuleTrait.CcMe => h.Cc.Any(p => m.Mine(p.Address)), RuleTrait.ToOrCcMe => to.Any(p => m.Mine(p.Address)),
                // Microsoft's words for this one leave open whether Cc counts, so a message that names the mailbox only there is left alone.
                RuleTrait.NotToMe => h.To.Any(p => m.Mine(p.Address)) ? false : h.Cc.Any(p => m.Mine(p.Address)) ? null : true,
                RuleTrait.Invitation => h.Kind == ItemKind.MeetingRequest, RuleTrait.Answer => h.Kind == ItemKind.MeetingResponse, RuleTrait.ReadReceipt => h.Kind == ItemKind.ReadReceipt, _ => m.Others?.HasFlag(trait)
            };
        if (c.Requested != null) yield return m.Others == null ? null : m.Requested != null && (c.Requested == RuleRequest.Any || c.Requested == m.Requested);
        if (c.HeaderContains != null) yield return Has(m.InternetHeaders, c.HeaderContains);
        if (c.Unknown != null) yield return null;
        if (c.Anywhere != null) yield return Has(h.Subject, c.Anywhere) == true ? true : Has(m.Text(), c.Anywhere);
        if (c.BodyContains != null) yield return Has(m.Text(), c.BodyContains);
    }

    static bool Named(MailAddress[] people, RuleWords words) => people.Any(p => Has(p.Address, words) == true || Has(p.Name, words) == true);
    static bool? Has(string? text, RuleWords words) => text == null ? null : words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
}

/// <summary>What a rule finds in a folder when somebody runs it by hand.</summary>
/// <param name="Fit">The messages it fits.</param>
/// <param name="Copied">Those of them that already have a copy in the folder the rule copies to. A second one would be of no use.</param>
/// <param name="Looked">How many messages the folder holds.</param>
/// <param name="Unclear">How many it can't be told of, because their text hasn't been read yet.</param>
/// <param name="Complete">False while older mail may still be missing here.</param>
public sealed record RuleFind(IReadOnlyList<MessageHeader> Fit, IReadOnlySet<MessageKey> Copied, int Looked, int Unclear, bool Complete);
