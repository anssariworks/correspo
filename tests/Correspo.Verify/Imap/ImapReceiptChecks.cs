using System.Text;
using Correspo.Verify.ImapFakes;

namespace Correspo.Verify;

/// <summary>Read receipts: only when the user says so, one at most, and a refusal is final.</summary>
sealed class ImapReceiptChecks : IChecks
{
    public string Area => "Imap receipts";
    public int Minimum => 25;
    const string Asks = "Disposition-Notification-To: Lena Ortiz <lena@cove.example>\r\n";

    public async Task RunAsync(Suite s)
    {
        foreach (var (name, traits) in new[] { ("ordinary", new Traits()), ("without keywords", new Traits { Keywords = false }), ("Gmail", new Traits { Gmail = true }) })
        {
            await using var w = new ImapWorld(s, "receipts", traits);
            foreach (var (subject, minute) in new[] { ("Plan", 1), ("Budget", 2), ("Cut", 3), ("Refused", 4) }) w.Post("INBOX", subject, minute: minute, to: "Mira at Reef <mira@reef.example>", labels: "\\Inbox", extra: Asks);
            await w.SyncAsync();
            s.Check(w.Header("Plan").ReadReceiptRequested && w.Header("Budget").ReadReceiptRequested, $"{name}: the question is there");
            await w.Provider.ContentAsync(w.Key("Plan"), default); await w.DoAsync(new MailChange.SetUnread([w.Key("Plan")], false));
            s.Equal(0, w.Server.Deliveries.Count, $"{name}: reading sends nothing");

            s.Check((await w.DoAsync(new MailChange.AnswerReceipt([w.Key("Plan")], true))).Ok, $"{name}: sent when the user agrees");
            var sent = w.Server.Deliveries.Single();
            s.Check(sent.To is ["lena@cove.example"] && sent.From == "mira@reef.example" && sent.Text.Contains("disposition-notification", StringComparison.Ordinal) && sent.Text.Contains("<plan@cove.example>", StringComparison.Ordinal) && sent.Text.Contains("rfc822; mira@reef.example", StringComparison.Ordinal), $"{name}: to the sender, from the address that was written to", $"{sent.From} {string.Join(',', sent.To)}");
            await w.DoAsync(new MailChange.AnswerReceipt([w.Key("Plan")], true));
            await w.RestartAsync();
            await w.DoAsync(new MailChange.AnswerReceipt([w.Key("Plan")], true));
            s.Equal(1, w.Server.Deliveries.Count, $"{name}: once, however often it is asked for");
            if (!traits.Gmail) s.Check(w.Server.Said("APPEND") == 0, $"{name}: and not kept among sent mail");

            s.Check((await w.DoAsync(new MailChange.AnswerReceipt([w.Key("Budget")], false))).Ok && w.Server.Deliveries.Count == 1, $"{name}: a refusal sends nothing");
            await w.DoAsync(new MailChange.AnswerReceipt([w.Key("Budget")], true));
            s.Equal(1, w.Server.Deliveries.Count, $"{name}: and can't be turned into a yes");
            await w.SyncAsync();
            s.Check(!w.Header("Plan").ReadReceiptRequested && !w.Header("Budget").ReadReceiptRequested && w.Header("Cut").ReadReceiptRequested, $"{name}: an answered question isn't asked again");
            s.Equal(traits.Keywords, w.Letter("Plan").Flags.Contains("$MDNSent") && w.Letter("Budget").Flags.Contains("$MDNSent"), $"{name}: other programs learn of it where the server can keep it");

            w.Server.Break("DOT", Fault.CutBefore);
            var unsure = await w.DoAsync(new MailChange.AnswerReceipt([w.Key("Cut")], true));
            s.Check(unsure is { Ok: false, Error: MailError.Timeout }, $"{name}: an uncertain one is told", unsure.Message);
            await w.DoAsync(new MailChange.AnswerReceipt([w.Key("Cut")], true));
            s.Equal(1, w.Server.Deliveries.Count, $"{name}: and not repeated");
            w.Server.Refused.Add("lena@cove.example");
            var refused = await w.DoAsync(new MailChange.AnswerReceipt([w.Key("Refused")], true));
            s.Check(!refused.Ok && refused.Error == MailError.Rejected, $"{name}: a refused one is told", refused.Message);
            w.Server.Refused.Clear();
            s.Check((await w.DoAsync(new MailChange.AnswerReceipt([w.Key("Refused")], true))).Ok && w.Server.Deliveries.Count == 2, $"{name}: and may be tried again");

            var junk = w.Post("Junk", "Win", labels: "\\Inbox", minute: 5, extra: Asks);
            if (traits.Gmail) w.Server.Mail.Move(junk, w.Server.Mail.Used("\\All"), w.Server.Mail.Used("\\Junk"));
            await w.SyncAsync();
            s.Check(!w.Header("Win").ReadReceiptRequested && !(await w.DoAsync(new MailChange.AnswerReceipt([w.Key("Win")], true))).Ok && w.Server.Deliveries.Count == 2, $"{name}: junk gets no receipt");
        }
        var built = Formats.Receipts.AskedBy(Encoding.UTF8.GetBytes(Asks + "\r\n"));
        s.Equal("lena@cove.example", built?.Address, "the request is read from the header");
    }
}
