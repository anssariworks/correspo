using System.Text.Json.Nodes;
using Correspo.Shell;
using static Correspo.Verify.OtherLab;

namespace Correspo.Verify;

/// <summary>Everything an inbox rule can hold in Microsoft Graph, one part at a time: read, told in the sentence, kept when something else changes, and written anew in a copy.</summary>
sealed class GraphRuleChecks : IChecks
{
    public string Area => "Microsoft rules in full";
    public int Minimum => 108;

    static JsonObject Person(string name, string address) => new() { ["emailAddress"] = new JsonObject { ["name"] = name, ["address"] = address } };
    static JsonArray Words(params string[] words) => new([.. words.Select(w => JsonValue.Create(w))]);
    static JsonArray Two => new(Person("Mia Stone", "mia@cove.example"), Person("Kim Vale", "kim@north.example"));

    /// <summary>Each predicate as Graph writes it, and how it has to read in the sentence. The names are those of Microsoft's messageRulePredicates.</summary>
    static readonly (string Name, Func<JsonNode> Value, string Says)[] predicates =
    [
        ("bodyContains", () => Words("offer", "proof"), "has “offer” or “proof” in the text"), ("bodyOrSubjectContains", () => Words("offer", "proof", "press run"), "has “offer”, “proof” or “press run” in the subject or the text"),
        ("categories", () => Words("Print", "Later"), "is categorised as Print or Later"), ("fromAddresses", () => Two, "is from Mia Stone or Kim Vale"), ("hasAttachments", () => true, "has an attachment"),
        ("headerContains", () => Words("List-Id"), "has “List-Id” in its internet headers"), ("importance", () => "low", "is marked low importance"), ("isApprovalRequest", () => true, "is a request for approval"),
        ("isAutomaticForward", () => true, "was forwarded automatically"), ("isAutomaticReply", () => true, "is an automatic reply"), ("isEncrypted", () => true, "is encrypted"), ("isMeetingRequest", () => true, "is an invitation"),
        ("isMeetingResponse", () => true, "is an answer to an invitation"), ("isNonDeliveryReport", () => true, "says that a message couldn't be delivered"), ("isPermissionControlled", () => true, "has restricted permissions"),
        ("isReadReceipt", () => true, "is a read receipt"), ("isSigned", () => true, "is digitally signed"), ("isVoicemail", () => true, "is a voicemail"), ("messageActionFlag", () => "doNotForward", "is flagged by its sender with “Do not forward”"),
        ("notSentToMe", () => true, "isn't addressed to you"), ("recipientContains", () => Words("press@", "news@"), "is sent to “press@” or “news@”"), ("senderContains", () => Words("stone", "vale"), "is from “stone” or “vale”"),
        ("sensitivity", () => "confidential", "is marked confidential"), ("sentCcMe", () => true, "has you in Cc"), ("sentOnlyToMe", () => true, "is sent only to you"), ("sentToAddresses", () => Two, "is sent to Mia Stone or Kim Vale"),
        ("sentToMe", () => true, "has you in To"), ("sentToOrCcMe", () => true, "has you in To or Cc"), ("subjectContains", () => Words("offer", "proof"), "has “offer” or “proof” in the subject"),
        ("withinSizeRange", () => new JsonObject { ["minimumSize"] = 500, ["maximumSize"] = 2048 }, "is between 500 KB and 2 MB")
    ];
    static readonly (string Name, Func<JsonNode> Value, string Says)[] actions =
    [
        ("assignCategories", () => Words("Print", "Later"), "categorise it as Print and Later"), ("copyToFolder", () => "folder-1", "copy it to Proofs"), ("delete", () => true, "delete it"), ("forwardAsAttachmentTo", () => Two, "forward it as an attachment to Mia Stone and Kim Vale"),
        ("forwardTo", () => Two, "forward it to Mia Stone and Kim Vale"), ("markAsRead", () => true, "mark it as read"), ("markImportance", () => "high", "mark it as high importance"), ("moveToFolder", () => "folder-1", "move it to Proofs"),
        ("permanentDelete", () => true, "delete it for good"), ("redirectTo", () => Two, "redirect it to Mia Stone and Kim Vale"), ("stopProcessingRules", () => true, "stop checking later rules")
    ];
    static string Sentence(MailRule rule) => RuleText.Sentence(rule, id => id == "folder-1" ? "Proofs" : null);
    static string? Said(JsonNode? part) => GraphOtherPeopleChecks.Said(part);

    static OtherLab With(string id, JsonObject? when, JsonObject? then, JsonObject? except = null)
    {
        var lab = new OtherLab(); lab.Graph.Rules[id] = new() { ["id"] = id, ["displayName"] = "Test", ["sequence"] = 1, ["isEnabled"] = true, ["conditions"] = when, ["actions"] = then, ["exceptions"] = except };
        return lab;
    }
    static async Task<MailRule> Only(OtherLab lab) => (await lab.Rules.RulesAsync("ann", default)).Single();

    public async Task RunAsync(Suite s)
    {
        foreach (bool merge in new[] { false, true }) await Each(s, merge);
        await Owner(s);
        await Unknown(s);
        await Shut(s);
        Finding(s);
    }

    /// <summary>Read, told, kept when something else is changed, and the same in a copy.</summary>
    static async Task Each(Suite s, bool merge)
    {
        string way = merge ? ", where parts are added to" : "";
        foreach (var (name, value, says) in predicates)
        {
            var lab = With("r", new() { [name] = value() }, new() { ["markAsRead"] = true }, new() { ["isSigned"] = false, ["isVoicemail"] = false, [name] = value() }); lab.Graph.MergeRules = merge; var rule = await Only(lab); string was = Said(new JsonObject { [name] = value() })!;
            bool told = Sentence(rule) == $"When a message {says}, mark it as read, except when it {says}.", known = rule is { Obstacle: null, When: { Nothing: false, Unknown: null }, Except: { Unknown: null } };
            // Another condition, another exception and another action, each beside the one that is looked at.
            RuleConditions More(RuleConditions c) => name == "subjectContains" ? c with { BodyContains = "extra" } : c with { SubjectContains = "extra" };
            var saved = await lab.Rules.SaveRuleAsync("ann", rule with { When = More(rule.When), Except = More(rule.Except!), Then = rule.Then with { Stop = true } }, default);
            string? Rest(string part) { var o = lab.Graph.Rules["r"][part]!.DeepClone().AsObject(); o.Remove(name == "subjectContains" ? "bodyContains" : "subjectContains"); foreach (var empty in o.Where(p => p.Value == null || p.Value is JsonValue v && v.TryGetValue(out bool on) && !on).Select(p => p.Key).ToList()) o.Remove(empty); return Said(o); }
            bool kept = Rest("conditions") == was && Rest("exceptions") == was;
            await lab.Rules.SaveRuleAsync("ann", rule, default); bool back = await Only(lab) == rule;
            var copy = await lab.Rules.SaveRuleAsync("ann", rule with { Id = "", Name = "Copy" }, default);
            bool same = Said(lab.Graph.Rules[copy.Id]["conditions"]) == was && Said(lab.Graph.Rules[copy.Id]["exceptions"]) == was;
            var without = await lab.Rules.SaveRuleAsync("ann", saved with { When = new(BodyContains: "only"), Except = null }, default);
            s.Check(told && known && kept && back && same && without.When == new RuleConditions(BodyContains: "only") && without.Except == null, $"{name} is read, told, kept, copied and taken out{way}", $"told {told} known {known} kept {kept} back {back} copied {same}: {Sentence(rule)} {lab.Graph.Rules["r"].ToJsonString()}");
        }
        foreach (var (name, value, says) in actions)
        {
            var lab = With("r", new() { ["subjectContains"] = Words("proof") }, new() { [name] = value() }); lab.Graph.MergeRules = merge; var rule = await Only(lab); string was = Said(new JsonObject { [name] = value() })!;
            bool told = Sentence(rule) == $"When a message has “proof” in the subject, {says}.", known = rule is { Obstacle: null, Then: { Nothing: false, Unknown: null } };
            RuleActions More(RuleActions a) => name == "markAsRead" ? a with { Category = "Extra" } : a with { MarkRead = true };
            await lab.Rules.SaveRuleAsync("ann", rule with { Then = More(rule.Then) }, default);
            var now = lab.Graph.Rules["r"]["actions"]!.DeepClone().AsObject(); bool added = now.Remove(name == "markAsRead" ? "assignCategories" : "markAsRead"); foreach (var empty in now.Where(p => p.Value == null).Select(p => p.Key).ToList()) now.Remove(empty);
            var copy = await lab.Rules.SaveRuleAsync("ann", rule with { Id = "", Name = "Copy" }, default); bool same = Said(lab.Graph.Rules[copy.Id]["actions"]) == was;
            var without = await lab.Rules.SaveRuleAsync("ann", rule with { Then = new(Category: "Only") }, default);
            s.Check(told && known && added && Said(now) == was && same && without.Then == new RuleActions(Category: "Only"), $"{name} is read, told, kept, copied and taken out{way}", $"told {told} known {known} copied {same}: {Sentence(rule)} {Said(now)}");
        }
    }

    /// <summary>The kind of rule this was built for: several words in the subject or the text, made in Outlook.</summary>
    static async Task Owner(Suite s)
    {
        var lab = With("r", new() { ["bodyOrSubjectContains"] = Words("annual report", "AR26", "تقرير") }, new() { ["copyToFolder"] = "folder-1", ["stopProcessingRules"] = true }); var rule = await Only(lab);
        s.Equal("When a message has “annual report”, “AR26” or “\u2068تقرير\u2069” in the subject or the text, copy it to Proofs and stop checking later rules.", Sentence(rule), "a rule with several words reads as what it does");
        rule = await lab.Rules.SaveRuleAsync("ann", rule with { When = rule.When with { Anywhere = new([.. rule.When.Anywhere!, "sustainability"]) } }, default);
        s.Equal("""{"conditions":{"bodyOrSubjectContains":["annual report","AR26","\u062A\u0642\u0631\u064A\u0631","sustainability"]}}""", lab.Graph.Last("PATCH", "").Body!.ToJsonString(), "a word more sends the words and nothing else");
        s.Equal(1, lab.Graph.Count("PATCH", ""), "in one step");
        await lab.Rules.SaveRuleAsync("ann", rule with { When = rule.When with { Anywhere = new(rule.When.Anywhere!.Reverse().Select(w => w.ToUpperInvariant())) } }, default);
        s.Equal(1, lab.Graph.Count("PATCH", ""), "the same words in another order or case aren't a change");
        s.Equal("When a message is from “stone” and has “offer” in the subject, delete it, except when it has you in To or is an invitation.", Sentence(new("", "x", true, 1, new("stone", "offer"), new() { Is = RuleTrait.ToMe | RuleTrait.Invitation }, new(Delete: true))), "conditions go together, and each exception counts alone");
    }

    static async Task Unknown(Suite s)
    {
        JsonObject New() => new() { ["isSomethingNew"] = true, ["moonPhase"] = new JsonObject { ["names"] = Words("full", "new"), ["@odata.type"] = "x" } };
        var lab = With("r", New(), new() { ["markAsRead"] = true, ["playSound"] = "bell" }, New()); var rule = await Only(lab);
        s.Equal("When a message fits something Correspo doesn't know, mark it as read and do something Correspo doesn't know, except when it fits something Correspo doesn't know.", Sentence(rule), "what isn't known is told, and never as every message");
        s.Check(rule.Obstacle == null && !rule.When.Nothing, "such a rule can be edited");
        foreach (bool merge in new[] { false, true })
        {
            lab = With("r", New(), new() { ["markAsRead"] = true, ["playSound"] = "bell" }, New()); lab.Graph.MergeRules = merge; rule = await Only(lab);
            // It changed in Outlook since it was read here. The newer unknown part is the one that stays.
            lab.Graph.Rules["r"]["conditions"]!["isSomethingNew"] = "often";
            await lab.Rules.SaveRuleAsync("ann", rule with { When = rule.When with { From = "bob" }, Except = rule.Except! with { SubjectContains = "draft" }, Then = rule.Then with { Category = "Print" } }, default);
            var now = lab.Graph.Rules["r"];
            s.Check(Said(now["conditions"]!["moonPhase"]) == Said(New()["moonPhase"]) && now["conditions"]!["isSomethingNew"]!.GetValue<string>() == "often" && now["exceptions"]!["isSomethingNew"]!.GetValue<bool>() && now["actions"]!["playSound"]!.GetValue<string>() == "bell" && now["conditions"]!["senderContains"]![0]!.GetValue<string>() == "bob",
                "an unknown part goes back as it came" + (merge ? ", where parts are added to" : ""), now.ToJsonString());
        }
        var copy = await lab.Rules.SaveRuleAsync("ann", (await Only(lab)) with { Id = "", Name = "Copy" }, default);
        s.Equal((Said(lab.Graph.Rules["r"]["conditions"]), Said(lab.Graph.Rules["r"]["actions"])), (Said(lab.Graph.Rules[copy.Id]["conditions"]), Said(lab.Graph.Rules[copy.Id]["actions"])), "and into a copy");

        lab = With("r", new() { ["importance"] = "urgent", ["subjectContains"] = Words("proof") }, new() { ["markAsRead"] = true }); rule = await Only(lab);
        s.Equal("When a message has “proof” in the subject and fits something Correspo doesn't know, mark it as read.", Sentence(rule), "a new value of a known part is unknown as well");
        s.Equal("NotSupported: This rule uses something Microsoft 365 doesn't describe to Correspo, so a change here would lose it. Change it in Outlook.", await Refusal(() => lab.Rules.SaveRuleAsync("ann", rule with { When = rule.When with { Importance = Importance.High } }, default)), "and isn't written over");
        await lab.Rules.SaveRuleAsync("ann", rule with { When = rule.When with { SubjectContains = "print" } }, default);
        s.Equal("urgent print", $"{lab.Graph.Rules["r"]["conditions"]!["importance"]} {lab.Graph.Rules["r"]["conditions"]!["subjectContains"]![0]}", "while the rest can change");

        lab = With("r", new() { ["sensitivity"] = "unknownFutureValue" }, new() { ["markAsRead"] = true }); rule = await Only(lab);
        s.Check(rule.Obstacle?.StartsWith("This rule uses something Microsoft 365 doesn't describe") == true && !rule.Fixed && Sentence(rule).StartsWith("When a message fits something Correspo doesn't know"), "a value the service hides can't be sent back, so the rule isn't edited", Sentence(rule));
        s.Check((await Refusal(() => lab.Rules.SaveRuleAsync("ann", rule with { Then = new(Delete: true), When = rule.When with { From = "bob" } }, default))).StartsWith("NotSupported: This rule uses something"), "also when somebody tries");
        await lab.Rules.SaveRuleAsync("ann", rule with { Enabled = false, Name = "Off" }, default);
        s.Equal("{\"displayName\":\"Off\",\"isEnabled\":false}", lab.Graph.Last("PATCH", "").Body!.ToJsonString(), "it can still be named and switched");
    }

    static async Task Shut(Suite s)
    {
        var lab = With("r", null, new() { ["markAsRead"] = true }); lab.Graph.Rules["r"]["isReadOnly"] = true; var rule = await Only(lab);
        s.Equal(("Microsoft 365 lets only Outlook change this rule.", true, "When a message fits something the mail service doesn't describe, mark it as read."), (rule.Obstacle, rule.Fixed, Sentence(rule)), "a rule only Outlook may change says so and claims nothing about the rest");
        lab = With("r", null, null); lab.Graph.Rules["r"]["hasError"] = true; rule = await Only(lab);
        s.Check(rule is { Faulty: true, Fixed: false, Obstacle: not null } && Sentence(rule) == "When a message fits something the mail service doesn't describe, do something the mail service doesn't describe.", "a rule with a fault that isn't told whole isn't edited", Sentence(rule));
        lab = With("r", new() { ["subjectContains"] = Words("proof") }, new() { ["moveToFolder"] = "gone" }); lab.Graph.Rules["r"]["hasError"] = true; rule = await Only(lab);
        s.Check(rule is { Faulty: true, Obstacle: null } && RuleText.Broken(rule, _ => null), "one whose folder is gone can be mended");
        s.Equal("folder-1", (await lab.Rules.SaveRuleAsync("ann", rule with { Then = new("folder-1") }, default)).Then.MoveTo, "by choosing another");
    }

    /// <summary>What the index alone can tell, and what it can't.</summary>
    static void Finding(Suite s)
    {
        var mail = new MessageHeader { Key = new("ann", "1"), FolderId = "inbox", From = new("Mia Stone", "mia@cove.example"), To = [new("", Self)], Subject = "Offer", Size = 600 * 1024 };
        bool? Fits(RuleConditions when, RuleConditions? except = null, string? text = "the text") => RuleMatch.Fits(new("", "x", true, 1, when, except, new(MarkRead: true)), new(mail, () => text, OtherLab.Account.IsSelf));
        s.Equal((true, true, null, false), (Fits(new(BodyContains: "TEXT")), Fits(new() { Anywhere = "offer" }, text: null), Fits(new() { Anywhere = "invoice" }, text: null), Fits(new("bob", BodyContains: "x"), text: null)), "text that isn't here yet leaves the answer open only where it would decide");
        s.Equal((null, null, null), (Fits(new() { Is = RuleTrait.Encrypted }), Fits(new() { HeaderContains = "x" }), Fits(new("stone") { Unknown = "{}" })), "what the index doesn't hold is never taken for a yes");
        s.Equal((null, false, true), (Fits(new("stone"), new() { Is = RuleTrait.Signed }), Fits(new("stone"), new(SubjectContains: "offer") { Is = RuleTrait.Signed }), Fits(new("stone"), new("bob"))), "nor for a no among the exceptions");
        s.Equal((true, true, false), (Fits(new() { Size = new(600, null) }), Fits(new() { Size = new(100, 600) }), Fits(new() { Size = new(null, 599) })), "both ends of a size range belong to it");
        s.Equal((true, true, false), (Fits(new(OnlyToMe: true)), Fits(new() { Is = RuleTrait.ToMe | RuleTrait.ToOrCcMe }), Fits(new() { Is = RuleTrait.NotToMe })), "me is every address of the mailbox");
        mail = mail with { To = [new("", "bob@cove.example")], Cc = [new("", "A.Reed@cove.example")] };
        s.Equal((null, true, false), (Fits(new() { Is = RuleTrait.NotToMe }), Fits(new() { Is = RuleTrait.CcMe }), Fits(new() { Is = RuleTrait.ToMe })), "where Microsoft's words leave it open, so does Correspo");
    }
}
