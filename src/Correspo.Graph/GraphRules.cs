using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>
/// Rules of the Inbox, which Exchange runs itself. Everything Graph can say about a rule has its place in <see cref="MailRule"/>. What it may say one day stays in the rule as it came
/// and goes back with it.
/// </summary>
internal sealed class GraphRules : IMailRules
{
    const string Rules = "me/mailFolders/inbox/messageRules", Missing = "That rule no longer exists.", Closed = "Microsoft 365 lets only Outlook change this rule.",
        Untold = "Microsoft 365 reports a problem with this rule and doesn't tell all of it, so a change here could lose a part. Change it in Outlook, or delete it and make a new one.",
        Veiled = "This rule uses something Microsoft 365 doesn't describe to Correspo, so a change here would lose it. Change it in Outlook.";
    /// <summary>What Graph writes in place of a value that the program asking is too old for. It can't be sent back.</summary>
    const string Hidden = "unknownFutureValue";
    static readonly (string Name, RuleTrait Trait)[] traits =
    [
        ("sentToMe", RuleTrait.ToMe), ("sentCcMe", RuleTrait.CcMe), ("sentToOrCcMe", RuleTrait.ToOrCcMe), ("notSentToMe", RuleTrait.NotToMe), ("isMeetingRequest", RuleTrait.Invitation), ("isMeetingResponse", RuleTrait.Answer),
        ("isReadReceipt", RuleTrait.ReadReceipt), ("isAutomaticReply", RuleTrait.AutomaticReply), ("isAutomaticForward", RuleTrait.Forwarded), ("isNonDeliveryReport", RuleTrait.DeliveryReport), ("isEncrypted", RuleTrait.Encrypted),
        ("isSigned", RuleTrait.Signed), ("isVoicemail", RuleTrait.Voicemail), ("isApprovalRequest", RuleTrait.ApprovalRequest), ("isPermissionControlled", RuleTrait.Protected)
    ];

    readonly GraphClient client;
    readonly string own;
    public GraphRules(GraphClient client, Account account, TimeProvider clock) => (this.client, own) = (client, account.Id);

    public bool Flags => false;
    public bool SeesNoFiles => false;
    public Task<IReadOnlyList<MailRule>> RulesAsync(string account, CancellationToken cancel) => Told<IReadOnlyList<MailRule>>(async () =>
    {
        Meant(own, account);
        List<MailRule> rules = [];
        await foreach (var page in client.PagesAsync(Rules, cancel).ConfigureAwait(false)) rules.AddRange(List(page, "value").Select(Read));
        return [.. rules.OrderBy(r => r.Order)];
    });

    // Reading

    /// <summary>One part of a rule. Every value that is taken out is understood, and what is left over in the end is what Correspo has no word for.</summary>
    sealed class Taking(JsonElement? part)
    {
        readonly Dictionary<string, JsonElement> left = part is { ValueKind: JsonValueKind.Object } p ? p.EnumerateObject().Where(v => !v.Name.StartsWith('@') && Used(v.Value)).ToDictionary(v => v.Name, v => v.Value) : [];
        static bool Used(JsonElement v) => v.ValueKind switch { JsonValueKind.Null or JsonValueKind.False or JsonValueKind.Undefined => false, JsonValueKind.Array => v.GetArrayLength() > 0, JsonValueKind.String => v.GetString()!.Length > 0, _ => true };
        T? Take<T>(string name, Func<JsonElement, T?> read) { if (!left.TryGetValue(name, out var v) || read(v) is not { } value) return default; left.Remove(name); return value; }

        public bool Yes(string name) => Take<object>(name, v => v.ValueKind == JsonValueKind.True ? v : null) != null;
        public string? Text(string name) => Take(name, v => v.ValueKind == JsonValueKind.String ? v.GetString() : null);
        public RuleWords? Words(string name) => Take(name, v => v.ValueKind == JsonValueKind.Array && v.EnumerateArray().All(w => w.ValueKind == JsonValueKind.String) ? RuleWords.Of(v.EnumerateArray().Select(w => w.GetString()!)) : null);
        public RulePeople? People(string name) => Take(name, v => v.ValueKind == JsonValueKind.Array && v.EnumerateArray().Select(Person).ToList() is var all && all.All(a => a.Address.Length + a.Name.Length > 0) ? RulePeople.Of(all) : null);
        public T? One<T>(string name) where T : struct, Enum => Take<object>(name, v => v.ValueKind == JsonValueKind.String && Enum.TryParse<T>(v.GetString(), true, out var one) && Enum.IsDefined(one) ? one : null) as T?;
        public RuleSize? Size(string name) => Take(name, v => v.ValueKind == JsonValueKind.Object && v.EnumerateObject().All(x => x.Name.StartsWith('@') || x.Name is "minimumSize" or "maximumSize")
            && new RuleSize(Number(v, "minimumSize") is > 0 and var least ? least : null, Number(v, "maximumSize") is > 0 and var most ? most : null) is var size && (size.AtLeast ?? size.AtMost) != null ? size : null);
        public string? Rest => left.Count == 0 ? null : new JsonObject(left.Select(v => KeyValuePair.Create(v.Key, JsonNode.Parse(v.Value.GetRawText())))).ToJsonString();
    }

    /// <summary>Somebody without a name is sent, and comes back, with the address in its place.</summary>
    static MailAddress Person(JsonElement e) => Address(e) is var p && p.Name.Equals(p.Address, StringComparison.OrdinalIgnoreCase) ? p with { Name = "" } : p;

    static RuleConditions Conditions(JsonElement? part)
    {
        var e = new Taking(part);
        var c = new RuleConditions(e.Words("senderContains"), e.Words("subjectContains"), e.Words("bodyContains"), e.Words("recipientContains"), e.Yes("hasAttachments") ? true : null, e.One<Importance>("importance"), e.Yes("sentOnlyToMe"))
        {
            FromPeople = e.People("fromAddresses"), SentToPeople = e.People("sentToAddresses"), Anywhere = e.Words("bodyOrSubjectContains"), HeaderContains = e.Words("headerContains"), Category = e.Words("categories"),
            Sensitivity = e.One<Sensitivity>("sensitivity"), Size = e.Size("withinSizeRange"), Requested = e.One<RuleRequest>("messageActionFlag"), Is = traits.Aggregate(RuleTrait.None, (all, t) => e.Yes(t.Name) ? all | t.Trait : all)
        };
        return c with { Unknown = e.Rest };
    }
    static RuleActions Actions(JsonElement? part)
    {
        var e = new Taking(part);
        var a = new RuleActions(e.Text("moveToFolder"), e.Text("copyToFolder"), e.Yes("markAsRead"), false, e.Yes("delete"), e.Words("assignCategories"), e.People("forwardTo"), e.Yes("stopProcessingRules"))
        {
            ForwardAsFileTo = e.People("forwardAsAttachmentTo"), RedirectTo = e.People("redirectTo"), SetImportance = e.One<Importance>("markImportance"), Purge = e.Yes("permanentDelete")
        };
        return a with { Unknown = e.Rest };
    }
    static MailRule Read(JsonElement e)
    {
        RuleConditions when = Conditions(Part(e, "conditions")), except = Conditions(Part(e, "exceptions")); var then = Actions(Part(e, "actions"));
        bool shut = Yes(e, "isReadOnly"), faulty = Yes(e, "hasError");
        return new(Text(e, "id"), Text(e, "displayName"), Yes(e, "isEnabled"), Number(e, "sequence"), when, except.Nothing ? null : except, then)
        {
            Fixed = shut, Faulty = faulty, Obstacle = shut ? Closed : faulty && (when.Nothing || then.Nothing) ? Untold : new[] { when.Unknown, except.Unknown, then.Unknown }.Any(u => u?.Contains(Hidden) == true) ? Veiled : null
        };
    }

    // Comparing. Exchange may give words back in capitals or in another order and people under another name, and it minds none of that itself.

    static RuleWords? Plain(RuleWords? words) => RuleWords.Of(words?.Select(w => w.Trim().ToUpperInvariant()).Where(w => w.Length > 0).Distinct().Order(StringComparer.Ordinal));
    static RulePeople? Plain(RulePeople? people) => RulePeople.Of(people?.Select(p => (p.Address.Length > 0 ? p.Address : p.Name).Trim().ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal).Select(a => new MailAddress("", a)));
    static RuleConditions Plain(RuleConditions? c) => c == null ? new() : c with
    {
        From = Plain(c.From), SubjectContains = Plain(c.SubjectContains), BodyContains = Plain(c.BodyContains), SentTo = Plain(c.SentTo), FromPeople = Plain(c.FromPeople), SentToPeople = Plain(c.SentToPeople),
        Anywhere = Plain(c.Anywhere), HeaderContains = Plain(c.HeaderContains), Category = Plain(c.Category)
    };
    static RuleActions Plain(RuleActions a) => a with { Category = Plain(a.Category), ForwardTo = Plain(a.ForwardTo), ForwardAsFileTo = Plain(a.ForwardAsFileTo), RedirectTo = Plain(a.RedirectTo) };
    static bool Same(MailRule a, MailRule b) => a.Name.Trim() == b.Name.Trim() && Plain(a.When) == Plain(b.When) && Plain(a.Except) == Plain(b.Except) && Plain(a.Then) == Plain(b.Then);

    // Writing. Every name is written, those without a value as null, so that what should be gone can be named.

    static JsonNode? Listed(RuleWords? words) => RuleWords.Of(words?.Where(w => w.Trim().Length > 0)) is { } some ? new JsonArray([.. some.Select(w => JsonValue.Create(w))]) : null;
    /// <summary>Somebody who was there before goes back as they came. Exchange may know them by more than an address.</summary>
    static JsonNode? Listed(RulePeople? people, JsonElement? raw, string name) => people == null ? null : new JsonArray([.. people.Select(p =>
        raw is { } old && List(old, name).FirstOrDefault(r => Person(r) == p) is { ValueKind: JsonValueKind.Object } known ? JsonNode.Parse(known.GetRawText())
            : new JsonObject { ["emailAddress"] = new JsonObject { ["address"] = p.Address.Trim(), ["name"] = p.Name.Trim() is { Length: > 0 } called ? called : p.Address.Trim() } })]);
    static JsonNode? If(bool yes) => yes ? true : null;
    static string? Word<T>(T? one) where T : struct, Enum => one is { } value ? JsonNamingPolicy.CamelCase.ConvertName(value.ToString()) : null;

    static JsonObject Json(RuleConditions c, JsonElement? raw)
    {
        var made = new JsonObject
        {
            ["senderContains"] = Listed(c.From), ["subjectContains"] = Listed(c.SubjectContains), ["bodyContains"] = Listed(c.BodyContains), ["recipientContains"] = Listed(c.SentTo), ["hasAttachments"] = If(c.HasAttachment == true),
            ["importance"] = Word(c.Importance), ["sentOnlyToMe"] = If(c.OnlyToMe), ["fromAddresses"] = Listed(c.FromPeople, raw, "fromAddresses"), ["sentToAddresses"] = Listed(c.SentToPeople, raw, "sentToAddresses"),
            ["bodyOrSubjectContains"] = Listed(c.Anywhere), ["headerContains"] = Listed(c.HeaderContains), ["categories"] = Listed(c.Category), ["sensitivity"] = Word(c.Sensitivity), ["messageActionFlag"] = Word(c.Requested),
            ["withinSizeRange"] = c.Size is { } size ? new JsonObject(new[] { ("minimumSize", size.AtLeast), ("maximumSize", size.AtMost) }.Where(s => s.Item2 != null).Select(s => KeyValuePair.Create(s.Item1, (JsonNode?)s.Item2))) : null
        };
        foreach (var (name, trait) in traits) made[name] = If(c.Is.HasFlag(trait));
        return With(made, c.Unknown);
    }
    static JsonObject Json(RuleActions a, JsonElement? raw) => With(new()
    {
        ["moveToFolder"] = a.MoveTo, ["copyToFolder"] = a.CopyTo, ["markAsRead"] = If(a.MarkRead), ["delete"] = If(a.Delete), ["assignCategories"] = Listed(a.Category), ["forwardTo"] = Listed(a.ForwardTo, raw, "forwardTo"),
        ["stopProcessingRules"] = If(a.Stop), ["forwardAsAttachmentTo"] = Listed(a.ForwardAsFileTo, raw, "forwardAsAttachmentTo"), ["redirectTo"] = Listed(a.RedirectTo, raw, "redirectTo"), ["markImportance"] = Word(a.SetImportance), ["permanentDelete"] = If(a.Purge)
    }, a.Unknown);
    static JsonObject With(JsonObject made, string? unknown)
    {
        // A known name in here has a value Correspo couldn't read. It stays, and a new value beside it can't be right.
        if (unknown != null) foreach (var (name, value) in JsonNode.Parse(unknown)!.AsObject()) made[name] = made[name] == null ? value?.DeepClone() : throw new MailException(MailError.NotSupported, Veiled);
        return made;
    }
    static JsonObject Filled(JsonObject all) => new(all.Where(p => p.Value != null).Select(p => KeyValuePair.Create(p.Key, p.Value!.DeepClone()))!);

    public Task<MailRule> SaveRuleAsync(string account, MailRule rule, CancellationToken cancel, MailRule? opened = null) => Told(async () =>
    {
        Meant(own, account);
        if (string.IsNullOrWhiteSpace(rule.Name)) throw new MailException(MailError.Invalid, "Give the rule a name.");
        if (string.IsNullOrEmpty(rule.Id)) return await CreateAsync(rule, cancel).ConfigureAwait(false);

        var path = $"{Rules}/{Id(rule.Id)}";
        var raw = await Find(() => client.GetAsync(path, cancel)).ConfigureAwait(false) ?? throw new MailException(MailError.NotFound, Missing);
        var now = Read(raw); var fields = new JsonObject();
        if (now.Fixed) throw new MailException(MailError.ReadOnly, Closed);
        if (opened != null) rule = FieldChanges.Onto(opened, rule, now, FieldChanges.Rule);
        // What Correspo doesn't know is taken from the service, not from what was read some time ago.
        RuleConditions when = rule.When with { Unknown = now.When.Unknown }, except = (rule.Except ?? new()) with { Unknown = now.Except?.Unknown };
        rule = rule with { When = when, Except = except.Nothing ? null : except, Then = rule.Then with { Unknown = now.Then.Unknown } };
        if (now.Name.Trim() != rule.Name.Trim()) fields["displayName"] = rule.Name.Trim();
        if (now.Enabled != rule.Enabled) fields["isEnabled"] = rule.Enabled;
        if (now.Order != rule.Order) fields["sequence"] = rule.Order;
        Dictionary<string, JsonObject> parts = [];
        if (Plain(now.When) != Plain(when)) parts["conditions"] = Json(when, Part(raw, "conditions"));
        if (Plain(now.Except) != Plain(except)) parts["exceptions"] = Json(except, Part(raw, "exceptions"));
        if (Plain(now.Then) != Plain(rule.Then)) parts["actions"] = Json(rule.Then, Part(raw, "actions"));
        if (parts.Count > 0)
        {
            if (now.Obstacle is { } why) throw new MailException(MailError.NotSupported, why);
            Check(rule);
            foreach (var (name, part) in parts) fields[name] = Filled(part);
        }
        if (fields.Count == 0) return now;
        var saved = Read(await client.PatchAsync(path, fields, cancel).ConfigureAwait(false));
        if (parts.Count == 0 || Same(saved, rule)) return saved;
        // Whether a part is replaced or only added to isn't written down anywhere. A rule left half old could delete the wrong mail, so what should be gone is named once more.
        saved = Read(await client.PatchAsync(path, new JsonObject(parts.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))), cancel).ConfigureAwait(false));
        return Same(saved, rule) ? saved : throw new MailException(MailError.Rejected, "Microsoft 365 kept a part of the old rule. Look at the rule in the list before you rely on it.");
    });

    async Task<MailRule> CreateAsync(MailRule rule, CancellationToken cancel)
    {
        if (rule.Obstacle is { } why) throw new MailException(MailError.NotSupported, why);
        Check(rule);
        async Task<MailRule?> There() => (await RulesAsync(own, cancel).ConfigureAwait(false)).FirstOrDefault(r => Same(r, rule) && !r.Unsure);
        // The same rule under the same name is one whose answer was lost. Twice it would forward everything twice.
        if (await There().ConfigureAwait(false) is { } known) return known;
        var made = new JsonObject { ["displayName"] = rule.Name.Trim(), ["sequence"] = rule.Order, ["isEnabled"] = rule.Enabled, ["actions"] = Filled(Json(rule.Then, null)) };
        if (!rule.When.Nothing) made["conditions"] = Filled(Json(rule.When, null));
        if (rule.Except is { Nothing: false } except) made["exceptions"] = Filled(Json(except, null));
        try { return Read(await client.PostAsync(Rules, made, cancel).ConfigureAwait(false)); }
        catch (GraphException ex) when (ex.Lost)
        {
            try { if (await There().ConfigureAwait(false) is { } arrived) return arrived; } catch (MailException) { }
            throw;
        }
    }

    /// <summary>What Exchange has no word for is refused, never left out in silence.</summary>
    static void Check(MailRule rule)
    {
        static MailException No(string why) => new(MailError.NotSupported, why);
        if (rule.Then.Nothing) throw new MailException(MailError.Invalid, "Choose at least one thing for the rule to do.");
        if (rule.Then.Flag) throw No("Rules in Microsoft 365 can't flag a message. Give it a category instead.");
        if (rule.When.HasAttachment == false || rule.Except?.HasAttachment == false) throw No("Rules in Microsoft 365 can look for an attachment, but not for its absence.");
    }

    public Task DeleteRuleAsync(string account, string id, CancellationToken cancel) => Told(async () =>
    {
        Meant(own, account);
        try { await client.DeleteAsync($"{Rules}/{Id(id)}", cancel).ConfigureAwait(false); }
        catch (GraphException ex) when (ex.Error == MailError.NotFound) { throw new MailException(MailError.NotFound, Missing, ex); }
        return true;
    });
}
