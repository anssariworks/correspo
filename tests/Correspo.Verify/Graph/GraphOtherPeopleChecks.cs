using System.Net;
using System.Text.Json.Nodes;
using Correspo.Graph;
using static Correspo.Verify.OtherLab;

namespace Correspo.Verify;

/// <summary>People, contacts, pictures, automatic replies, rules and the profile of whoever signs in.</summary>
sealed class GraphOtherPeopleChecks : IChecks
{
    public string Area => "Microsoft people and rules";
    public int Minimum => 82;

    public async Task RunAsync(Suite s)
    {
        await Finding(s);
        await Contacts(s);
        await Pictures(s);
        await Replying(s);
        await Rules(s);
        await Foreign(s);
        await Profiles(s);
    }

    static async Task Finding(Suite s)
    {
        var lab = new OtherLab();
        lab.Graph.People = new(new JsonObject { ["displayName"] = "Bob Stone", ["scoredEmailAddresses"] = new JsonArray(new JsonObject { ["address"] = "bob@cove.example" }), ["jobTitle"] = "Editor", ["phones"] = new JsonArray(new JsonObject { ["type"] = "business", ["number"] = "+971 4 555 0101" }) },
            new JsonObject { ["displayName"] = "Stone team", ["scoredEmailAddresses"] = new JsonArray(new JsonObject { ["address"] = "stone@cove.example" }), ["personType"] = new JsonObject { ["class"] = "Group", ["subclass"] = "UnifiedGroup" } }, new JsonObject { ["displayName"] = "Stone nobody" });
        lab.Graph.Users = new(new JsonObject { ["displayName"] = "Bob Stone", ["mail"] = "Bob@cove.example" }, new JsonObject { ["displayName"] = "Mia Stone", ["mail"] = "mia@cove.example", ["department"] = "Press", ["mobilePhone"] = "+971 50 555 0102" }, new JsonObject { ["displayName"] = "Stone service", ["mail"] = null });
        var found = await lab.People.FindPeopleAsync("ann", " stone ", 20, default);
        s.Equal("Bob Stone, Stone team, Mia Stone", string.Join(", ", found.Select(p => p.Address.Name)), "people the user works with come first, then colleagues, each once and only with an address");
        s.Equal(("Editor", "+971 4 555 0101", true, "Press", "+971 50 555 0102"), (found[0].Title, found[0].Phone, found[1].Group, found[2].Department, found[2].Phone), "title, phone, department and groups are read");
        s.Check(found.All(p => p.Id == null), "nobody from the directory looks like a saved contact");
        s.Equal(("\"stone\"", "eventual"), (lab.Graph.Last("GET", "me/people").Query.Split("$search=")[1], lab.Graph.Last("GET", "users").Consistency), "the directory is searched the way it insists on");
        await lab.People.FindPeopleAsync("ann", "o\"ne\\", 5, default);
        s.Check(lab.Graph.Last("GET", "users").Query.EndsWith("$search=\"displayName:one\" OR \"mail:one\""), "quotation marks can't break out of the search");
        s.Equal(1, (await lab.People.FindPeopleAsync("ann", "stone", 1, default)).Count, "no more people than asked for");
        s.Equal(3, (await lab.People.FindPeopleAsync("ann", "", 50, default)).Count, "without a word to look for, everyone is listed");

        lab.Graph.Refuse = a => a.Path == "me/people" ? HttpStatusCode.Forbidden : null;
        s.Equal("Bob Stone, Mia Stone", string.Join(", ", (await lab.People.FindPeopleAsync("ann", "stone", 20, default)).Select(p => p.Address.Name)), "with one list closed the other one is enough");
        int asked = lab.Graph.Count("GET", "me/people"); await lab.People.FindPeopleAsync("ann", "ston", 20, default);
        s.Equal(asked, lab.Graph.Count("GET", "me/people"), "a closed list isn't asked again with every letter");
        lab.Clock.Now += TimeSpan.FromHours(2); lab.Graph.Refuse = a => a.Path == "users" ? HttpStatusCode.Forbidden : null;
        s.Equal("Bob Stone, Stone team", string.Join(", ", (await lab.People.FindPeopleAsync("ann", "stone", 20, default)).Select(p => p.Address.Name)), "later it is, and the other way round works too");
        var shut = new OtherLab(); shut.Graph.Refuse = _ => HttpStatusCode.Forbidden;
        s.Check((await Refusal(() => shut.People.FindPeopleAsync("ann", "stone", 20, default))).StartsWith("AccessDenied: Your organisation hasn't allowed"), "with both closed, that is said");
    }

    static async Task Contacts(Suite s)
    {
        var lab = new OtherLab(); var kim = new Person(new("Kim van Dijk", "kim@north.example"), "Printer", "North Press", "Sales", "+31 20 555 0101", Notes: "Paper samples");
        var saved = await lab.People.SaveContactAsync("ann", kim, default);
        s.Equal(kim, saved with { Id = null }, "a new contact comes back as written");
        var sent = lab.Graph.Contacts[saved.Id!];
        s.Equal("Kim van Dijk|Kim van|Dijk", $"{sent["displayName"]}|{sent["givenName"]}|{sent["surname"]}", "the last word of the name is the last name, as Outlook does it");
        sent["emailAddresses"]!.AsArray().Add(new JsonObject { ["address"] = "kim@home.example", ["name"] = "Kim" }); sent["birthday"] = "1980-01-01T00:00:00Z";
        var changed = await lab.People.SaveContactAsync("ann", saved with { Address = new("Kim van Dijk", "kim@new.example"), Title = null }, default);
        s.Equal(("kim@new.example", null, "kim@new.example kim@home.example"), (changed.Address.Address, changed.Title, string.Join(' ', lab.Graph.Contacts[saved.Id!]["emailAddresses"]!.AsArray().Select(a => a!["address"]))), "a new address replaces the one shown and leaves the others");
        s.Equal("emailAddresses jobTitle", string.Join(' ', lab.Graph.Last("PATCH", "me/contacts").Body!.Select(p => p.Key).Order(StringComparer.Ordinal)), "only what changed is sent");
        await lab.People.SaveContactAsync("ann", changed, default);
        s.Equal(1, lab.Graph.Count("PATCH", "me/contacts"), "nothing changed, nothing sent");
        sent["mobilePhone"] = null; sent["businessPhones"] = new JsonArray("+31 1", "+31 2");
        await lab.People.SaveContactAsync("ann", changed with { Phone = "+31 9" }, default);
        s.Equal("[\"\\u002B31 9\",\"\\u002B31 2\"]", lab.Graph.Contacts[saved.Id!]["businessPhones"]!.ToJsonString(), "a new number goes where the old one stood");
        await lab.People.SaveContactAsync("ann", new(new("أحمد", "")), default); await lab.People.SaveContactAsync("ann", new(new("", "zoe@north.example")), default);
        s.Equal(3, (await lab.People.ContactsAsync("ann", default)).Count, "a name alone or an address alone is enough");
        s.Check((await Refusal(() => lab.People.SaveContactAsync("ann", new(new(" ", "")), default))).StartsWith("Invalid"), "neither is not");
        lab.Graph.Trouble = a => a.Method == "POST" ? Mishap.After : Mishap.None;
        var lost = await lab.People.SaveContactAsync("ann", new(new("Lost Person", "lost@north.example")), default);
        s.Equal((4, "lost@north.example"), (lab.Graph.Contacts.Count, lost.Address.Address), "a contact whose answer was lost is there once");
        lab.Graph.Trouble = _ => Mishap.None;
        await lab.People.DeleteContactAsync("ann", saved.Id!, default);
        s.Equal(("NotFound: That contact no longer exists.", "NotFound: That contact no longer exists."), (await Refusal(() => lab.People.DeleteContactAsync("ann", saved.Id!, default)), await Refusal(() => lab.People.SaveContactAsync("ann", saved, default))), "a deleted contact can't be deleted or saved again");
    }

    static async Task Pictures(Suite s)
    {
        var lab = new OtherLab(); lab.Graph.Photos["bob@cove.example"] = [1, 2, 3]; lab.Graph.Photos["me"] = [4, 5];
        s.Equal(3, (await lab.People.PictureAsync("ann", "bob@cove.example", default))?.Length, "a colleague's picture arrives");
        s.Equal(2, (await lab.People.PictureAsync("ann", "A.Reed@cove.example", default))?.Length, "the user's own picture comes from their own place, also under another address of theirs");
        s.Equal(null, await lab.People.PictureAsync("ann", "eve@north.example", default), "somebody without a picture has none");
        int asked = lab.Graph.Requests.Count; await lab.People.PictureAsync("ann", "BOB@cove.example", default); await lab.People.PictureAsync("ann", "eve@north.example", default);
        s.Equal(asked, lab.Graph.Requests.Count, "neither a picture nor its absence is asked for twice");
        lab.Graph.Refuse = _ => HttpStatusCode.Forbidden;
        s.Equal(null, await lab.People.PictureAsync("ann", "mia@cove.example", default), "a picture that isn't shared is no picture");
        asked = lab.Graph.Requests.Count;
        s.Check(await lab.People.PictureAsync("ann", "/O=COVE/CN=BOB", default) == null && await lab.People.PictureAsync("ann", "a@b/../../me", default) == null && lab.Graph.Requests.Count == asked, "what isn't an address is never asked for");
        lab.Graph.Refuse = _ => null; lab.Graph.Photos["big@cove.example"] = new byte[2 << 20];
        s.Equal(null, await lab.People.PictureAsync("ann", "big@cove.example", default), "an enormous picture is left out");
        for (int i = 0; i < 520; i++) await lab.People.PictureAsync("ann", $"p{i}@north.example", default);
        asked = lab.Graph.Requests.Count; await lab.People.PictureAsync("ann", "p519@north.example", default); await lab.People.PictureAsync("ann", "bob@cove.example", default);
        s.Equal(asked + 1, lab.Graph.Requests.Count, "only so many are kept, the oldest go first");
        lab.Graph.Trouble = _ => Mishap.Before;
        s.Check((await Refusal(() => lab.People.PictureAsync("ann", "new@cove.example", default))).StartsWith("Offline"), "no connection isn't the same as no picture"); lab.Graph.Trouble = _ => Mishap.None;
        lab.Graph.Photos["new@cove.example"] = [9];
        s.Equal(1, (await lab.People.PictureAsync("ann", "new@cove.example", default))?.Length, "so it is asked for again later");
    }

    static async Task Replying(Suite s)
    {
        var lab = new OtherLab();
        lab.Graph.Replies = new()
        {
            ["status"] = "Scheduled", ["externalAudience"] = "contactsOnly", ["internalReplyMessage"] = "<html><body>Away</body></html>", ["externalReplyMessage"] = "<p>Back soon</p>",
            ["scheduledStartDateTime"] = GraphOtherCalendarChecks.Time("2026-03-28T18:00:00.0000000", "GMT Standard Time"), ["scheduledEndDateTime"] = GraphOtherCalendarChecks.Time("2026-03-30T18:00:00.0000000", "Europe/London")
        };
        var read = await lab.Replies.AutomaticRepliesAsync("ann", default);
        // London changes to summer time between the two, and this PC is in Dubai.
        s.Equal("Scheduled 2026-03-28 22:00 +4, 2026-03-30 21:00 +4", $"{read.Mode} {read.Start:yyyy-MM-dd HH:mm} +{read.Start!.Value.Offset.Hours}, {read.End:yyyy-MM-dd HH:mm} +{read.End!.Value.Offset.Hours}", "a schedule from another zone is right on this PC's clock");
        s.Equal((ExternalAudience.Contacts, "<html><body>Away</body></html>", "<p>Back soon</p>"), (read.Audience, read.InternalHtml, read.ExternalHtml), "audience and both texts are read");
        await lab.Replies.SetAutomaticRepliesAsync("ann", read with { Audience = ExternalAudience.Everyone }, default);
        var sent = lab.Graph.Last("PATCH", "me/mailboxSettings").Body!["automaticRepliesSetting"]!;
        s.Equal("scheduled all 2026-03-28T18:00:00.0000000 UTC 2026-03-30T17:00:00.0000000 UTC", $"{sent["status"]} {sent["externalAudience"]} {sent["scheduledStartDateTime"]!["dateTime"]} {sent["scheduledStartDateTime"]!["timeZone"]} {sent["scheduledEndDateTime"]!["dateTime"]} {sent["scheduledEndDateTime"]!["timeZone"]}", "it goes back as the same two moments");
        s.Equal(read with { Audience = ExternalAudience.Everyone }, await lab.Replies.AutomaticRepliesAsync("ann", default), "what was saved is what is read");
        await lab.Replies.SetAutomaticRepliesAsync("ann", new(AutoReplyMode.On, null, null, "<p>In</p>", "", ExternalAudience.None), default);
        read = await lab.Replies.AutomaticRepliesAsync("ann", default);
        s.Equal((AutoReplyMode.On, null, null, ExternalAudience.None), (read.Mode, read.Start, read.End, read.Audience), "replies without a schedule show none, whatever dates the service still holds");
        await lab.Replies.SetAutomaticRepliesAsync("ann", read with { Mode = AutoReplyMode.Off }, default); read = await lab.Replies.AutomaticRepliesAsync("ann", default);
        s.Equal((AutoReplyMode.Off, "<p>In</p>"), (read.Mode, read.InternalHtml), "switched off, the text stays for the next time");
        s.Check((await Refusal(() => lab.Replies.SetAutomaticRepliesAsync("ann", read with { Mode = AutoReplyMode.Scheduled, Start = lab.Clock.Now, End = lab.Clock.Now }, default))).StartsWith("Invalid: Choose a start and a later end"), "a schedule needs an end after its start");
        lab.Graph.Refuse = _ => HttpStatusCode.Forbidden;
        s.Check((await Refusal(() => lab.Replies.AutomaticRepliesAsync("ann", default))).StartsWith("AccessDenied"), "settings the organisation keeps closed say so");
    }

    static async Task Rules(Suite s)
    {
        foreach (bool merge in new[] { false, true })
        {
            var lab = new OtherLab(); lab.Graph.MergeRules = merge; var way = merge ? " (parts are added to)" : " (parts are replaced)";
            var rule = new MailRule("", "Proofs", true, 3, new("bob@cove.example", "proof", null, "press@cove.example", true, Importance.High, true), new(SubjectContains: "draft"), new("folder-1", null, true, false, false, "Print", "kim@north.example", true));
            var saved = await lab.Rules.SaveRuleAsync("ann", rule, default);
            s.Equal(rule, saved with { Id = "" }, "every condition and action Microsoft has comes back" + way);
            s.Equal(saved, (await lab.Rules.RulesAsync("ann", default)).Single(), "and is in the list" + way);
            await lab.Rules.SaveRuleAsync("ann", saved, default);
            s.Equal(0, lab.Graph.Count("PATCH", ""), "a rule saved unchanged is left alone" + way);
            await lab.Rules.SaveRuleAsync("ann", saved with { Enabled = false }, default);
            s.Equal("{\"isEnabled\":false}", lab.Graph.Last("PATCH", "").Body!.ToJsonString(), "switching a rule sends just that" + way);
            var next = saved with { Enabled = false, When = new(SubjectContains: "proof"), Except = null, Then = new("folder-2") };
            s.Equal(next, await lab.Rules.SaveRuleAsync("ann", next, default), "conditions and actions that were taken out are really gone" + way);
            var all = next with { When = new() };
            s.Equal(all, await lab.Rules.SaveRuleAsync("ann", all, default), "also the last one" + way);
        }
        var one = new OtherLab(); one.Graph.KeepRules = true; var kept = await one.Rules.SaveRuleAsync("ann", new("", "Kept", true, 1, new("bob", "proof"), null, new(MarkRead: true)), default);
        s.Check((await Refusal(() => one.Rules.SaveRuleAsync("ann", kept with { When = new("bob") }, default))).StartsWith("Rejected: Microsoft 365 kept a part of the old rule."), "a rule that didn't become what was asked for is reported");

        var twice = new OtherLab(); var again = new MailRule("", "Forward", true, 1, new("bob"), null, new(ForwardTo: "kim@north.example")); twice.Graph.Trouble = a => a.Method == "POST" ? Mishap.After : Mishap.None;
        var first = await twice.Rules.SaveRuleAsync("ann", again, default); await twice.Rules.SaveRuleAsync("ann", again, default);
        s.Equal((1, "Forward"), (twice.Graph.Rules.Count, first.Name), "a rule whose answer was lost doesn't forward everything twice");
        twice.Graph.Trouble = _ => Mishap.None; twice.Graph.Rules[first.Id]["conditions"]!["senderContains"] = new JsonArray("BOB");
        await twice.Rules.SaveRuleAsync("ann", again with { Id = first.Id }, default);
        s.Equal(0, twice.Graph.Count("PATCH", ""), "words given back in capitals aren't a change");
        foreach (var (then, when, except, sentence) in new (RuleActions, RuleConditions, RuleConditions?, string)[]
        {
            (new(Flag: true), new("bob"), null, "NotSupported: Rules in Microsoft 365 can't flag a message."), (new(MarkRead: true), new(HasAttachment: false), null, "NotSupported: Rules in Microsoft 365 can look for an attachment"), (new(), new("bob"), null, "Invalid: Choose at least one thing"),
            (new(MarkRead: true), new("bob"), new(HasAttachment: false), "NotSupported: Rules in Microsoft 365 can look for an attachment, but not for its absence.")
        })
            s.Check((await Refusal(() => twice.Rules.SaveRuleAsync("ann", new("", "No", true, 1, when, except, then), default))).StartsWith(sentence), "refused, not left out: " + sentence);
        s.Equal((false, false), (twice.Rules.Flags, twice.Rules.SeesNoFiles), "what Exchange has no word for isn't offered either");
        await twice.Rules.DeleteRuleAsync("ann", first.Id, default);
        s.Equal(("NotFound: That rule no longer exists.", "NotFound: That rule no longer exists."), (await Refusal(() => twice.Rules.DeleteRuleAsync("ann", first.Id, default)), await Refusal(() => twice.Rules.SaveRuleAsync("ann", first, default))), "a deleted rule can't be deleted or saved again");
    }

    static async Task Foreign(Suite s)
    {
        var lab = new OtherLab();
        void Put(string id, int order, JsonObject? when, JsonObject then, JsonObject? except = null) => lab.Graph.Rules[id] = new() { ["id"] = id, ["displayName"] = id, ["sequence"] = order, ["isEnabled"] = true, ["conditions"] = when, ["actions"] = then, ["exceptions"] = except };
        Put("header", 2, new() { ["headerContains"] = new JsonArray("List-Id"), ["isSigned"] = false }, new() { ["delete"] = true });
        Put("several", 1, new() { ["senderContains"] = new JsonArray("bob", "eve") }, new() { ["markImportance"] = "high", ["markAsRead"] = true });
        Put("exact", 3, new() { ["isSigned"] = false, ["sentToMe"] = false, ["fromAddresses"] = new JsonArray(new JsonObject { ["emailAddress"] = new JsonObject { ["name"] = "Bob", ["address"] = "bob@cove.example" } }) }, new() { ["moveToFolder"] = "folder-1" });
        Put("either", 4, null, new() { ["markAsRead"] = true }, new() { ["subjectContains"] = new JsonArray("a"), ["senderContains"] = new JsonArray("b") });
        var before = lab.Graph.Rules.ToDictionary(r => r.Key, r => (When: Said(r.Value["conditions"]), Then: Said(r.Value["actions"])));
        var rules = (await lab.Rules.RulesAsync("ann", default)).ToDictionary(r => r.Id);
        s.Equal("several header exact either", string.Join(' ', rules.Keys), "rules come in the order they run");
        s.Equal((new RuleWords(["bob", "eve"]), null, null, new RulePeople([new("Bob", "bob@cove.example")])), (rules["several"].When.From, rules["several"].When.FromPeople, rules["exact"].When.From, rules["exact"].When.FromPeople), "parts of a name and exact people are kept apart, all of them");
        s.Check(rules.Values.All(r => r.Obstacle == null), "and every one of these can be edited");
        foreach (var id in new[] { "header", "several", "either" })
        {
            var rule = rules[id];
            await lab.Rules.SaveRuleAsync("ann", rule with { Then = rule.Then with { Category = "Print" } }, default); var then = lab.Graph.Rules[id]["actions"]!.DeepClone().AsObject();
            s.Check(then.Remove("assignCategories") && Said(then) == before[id].Then && Said(lab.Graph.Rules[id]["conditions"]) == before[id].When, "a change to one part leaves the others as they are: " + id, then.ToJsonString());
            await lab.Rules.SaveRuleAsync("ann", rule, default);
            s.Equal(before[id].Then, Said(lab.Graph.Rules[id]["actions"]), "and taken back it is as before: " + id);
            var copy = await lab.Rules.SaveRuleAsync("ann", rule with { Id = "", Name = id + " copy", Enabled = false }, default);
            s.Equal((rule.When, rule.Except, rule.Then), (copy.When, copy.Except, copy.Then), "a copy does the same: " + id); lab.Graph.Rules.Remove(copy.Id);
            await lab.Rules.SaveRuleAsync("ann", rule with { Enabled = false, Order = 9, Name = id + "!" }, default);
            var now = lab.Graph.Rules[id];
            s.Equal((id + "!", false, 9, before[id].When, before[id].Then), (now["displayName"]!.GetValue<string>(), now["isEnabled"]!.GetValue<bool>(), now["sequence"]!.GetValue<int>(), Said(now["conditions"]), Said(now["actions"])), "it can still be named, moved and switched off, and loses nothing: " + id);
        }
        await lab.Rules.SaveRuleAsync("ann", rules["exact"] with { When = rules["exact"].When with { SubjectContains = "proof" } }, default);
        var exact = lab.Graph.Rules["exact"]["conditions"]!;
        s.Check(exact["fromAddresses"]?[0]!["emailAddress"]!["address"]!.GetValue<string>() == "bob@cove.example" && exact["senderContains"] == null && exact["subjectContains"]![0]!.GetValue<string>() == "proof", "an exact address stays exact when another condition is added");
        lab.Graph.Rules["exact"]["isReadOnly"] = true;
        s.Check((await Refusal(() => lab.Rules.SaveRuleAsync("ann", rules["exact"] with { Enabled = false }, default))).StartsWith("ReadOnly"), "a rule only Outlook may change says so");
        s.Equal(4, lab.Graph.Rules.Count, "and none was added on the way");
    }

    /// <summary>What a part says, whatever order its names stand in.</summary>
    internal static string? Said(JsonNode? part)
    {
        static JsonNode? In(JsonNode? n) => n switch { JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, In(p.Value)))), JsonArray a => new JsonArray([.. a.Select(In)]), _ => n?.DeepClone() };
        return In(part)?.ToJsonString();
    }

    static async Task Profiles(Suite s)
    {
        async Task<Profile> Read(JsonObject me) => await GraphProfile.ReadAsync(new OtherSignIn(), new FakeGraphOther { Me = me }, default);
        s.Equal(new Profile("1", "Ann Reed", "Editor", "+971 50 555 0100", "ann@cove.example"), await Read(new() { ["id"] = "1", ["givenName"] = "Ann", ["surname"] = "Reed", ["displayName"] = "REED Ann (Press)", ["jobTitle"] = "Editor", ["mobilePhone"] = "+971 50 555 0100", ["mail"] = "ann@cove.example", ["userPrincipalName"] = "areed@cove.example" }), "a complete profile is read");
        s.Equal(new Profile("2", "Press office", "", "", "press@cove.example"), await Read(new() { ["id"] = "2", ["givenName"] = null, ["surname"] = "", ["displayName"] = "Press office", ["jobTitle"] = null, ["mail"] = null, ["userPrincipalName"] = "press@cove.example" }), "what is missing becomes empty text or the next best thing");
        s.Equal("Ann", (await Read(new() { ["givenName"] = "Ann" })).Name, "half a name is a name");
        var shut = new FakeGraphOther { Refuse = _ => HttpStatusCode.Forbidden };
        s.Check((await Refusal(() => GraphProfile.ReadAsync(new OtherSignIn(), shut, default))).StartsWith("AccessDenied"), "a refusal is told in a sentence");
    }
}
