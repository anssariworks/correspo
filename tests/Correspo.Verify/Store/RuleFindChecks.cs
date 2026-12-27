using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

/// <summary>What a rule finds when somebody runs it by hand: exactly the messages of one folder that it fits, and nothing where that can't be told.</summary>
public sealed class RuleFindChecks : IChecks
{
    public string Area => "Store rules by hand";
    public int Minimum => 9;

    public async Task RunAsync(Suite suite)
    {
        await using var w = new StoreWorld(suite, "rules");
        MailAddress elsewhere = new("Bob Stone", "bob@cove.example"); w.AddAccount("b", elsewhere);
        w.Mail("Offer for the press run", Nora, body: "Paper and ink"); w.Mail("Lunch", Nora, body: "The OFFER is attached"); w.Mail("Lunch again", Nora, body: "Tomorrow"); w.Mail("Offer, answered", Lina, body: "Thanks");
        var filed = w.Mail("Offer, filed", Nora); w.Provider.Put(filed with { FolderId = "archive" });
        w.Mail("Offer for somebody else", Nora, [elsewhere], account: "b");
        var hidden = w.Mail("Unread by Correspo", Nora, body: "offer"); w.Provider.BeforeContent = (key, _) => key == hidden.Key ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask;
        await w.OpenAsync(suite, indexed: false); await suite.Until(() => w.Box.Status is { Busy: false, IndexComplete: true }, "the text that can be read");
        Task<RuleFind> Fits(RuleConditions when, RuleActions? then = null, RuleConditions? except = null, string folder = "inbox") => w.Box.FitsAsync(new("", "x", true, 1, when, except, then ?? new(MarkRead: true)), "a", folder, None);
        static string Subjects(RuleFind f) => string.Join('|', f.Fit.Select(h => h.Subject).Order(StringComparer.Ordinal));

        var any = await Fits(new() { Anywhere = "offer" });
        suite.Equal("Lunch|Offer for the press run|Offer, answered", Subjects(any), "words are found in the subject and in the text, in this folder of this mailbox alone");
        suite.Equal((5, 1, true), (any.Looked, any.Unclear, any.Complete), "a message whose text isn't here is counted as open, not as a no");
        suite.Equal("Lunch", Subjects(await Fits(new(BodyContains: "offer"))), "the text alone is the text alone");
        suite.Equal("Lunch|Offer for the press run", Subjects(await Fits(new() { Anywhere = "offer" }, except: new() { FromPeople = Lina.Address, SubjectContains = "nothing" })), "any one exception takes a message out");
        var none = await Fits(new() { Is = RuleTrait.Encrypted }); suite.Equal((0, 5), (none.Fit.Count, none.Unclear), "what the index doesn't hold fits nothing");
        suite.Equal("Offer, filed", Subjects(await Fits(new(SubjectContains: "offer"), folder: "archive")), "another folder has its own answer");

        // The same message in the folder the rule copies to.
        var first = w.Provider[any.Fit.First(h => h.Subject.StartsWith("Offer for")).Key]!; w.Provider.Put(first with { Key = new("a", "copy"), FolderId = "archive" }); await w.Box.SyncAsync(None);
        var copied = await Fits(new() { Anywhere = "offer" }, new(CopyTo: "archive"));
        suite.Equal((3, first.Key), (copied.Fit.Count, copied.Copied.Single()), "a message that was copied there before is known by its own number");
        suite.Equal(0, (await Fits(new() { Anywhere = "offer" }, new(MoveTo: "archive"))).Copied.Count, "which matters only for copies");

        for (int i = 0; i < 3000; i++) w.Mail("Bulk " + i, Nora, body: ""); await w.Box.SyncAsync(None);
        var time = System.Diagnostics.Stopwatch.StartNew(); var many = await Fits(new(SubjectContains: "bulk 29")); time.Stop();
        suite.Check(many.Fit.Count == 111 && time.ElapsedMilliseconds < 1500, "three thousand messages are looked through at once", $"{many.Fit.Count} in {time.ElapsedMilliseconds} ms");
    }
}
