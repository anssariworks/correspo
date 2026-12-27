using System.Windows.Controls;
using Correspo.Shell;
using MimeKit;
using static Correspo.Verify.ToolBench;

namespace Correspo.Verify;

/// <summary>Outlook's "Resend this message", from the menu of a sent message to the mailboxes it arrives in.</summary>
sealed class ResendChecks : IChecks
{
    public string Area => "Sending again";
    public int Minimum => 10;
    public int Order => 18;

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "sending-again", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync(); w.Desk.Pref.HoldSeconds = 0;
        const string subject = "FW: Harbour Logistics | Drawings"; byte[] drawing = [1, 2, 3, 4]; MessageKey key;
        using (var first = new MimeMessage { Subject = subject, Date = w.Clock.GetUtcNow(), MessageId = "drawings@northline.example" })
        {
            first.From.Add(new MailboxAddress("Sam", Mail.Sam)); first.To.Add(new MailboxAddress("Dana", Mail.Dana)); first.Cc.Add(new MailboxAddress("Priya", Mail.Priya));
            first.Body = new Multipart("mixed") { new TextPart("html") { Text = "<p>Here are the <b>drawings</b>.</p>" }, new MimePart("application", "pdf") { FileName = "Plan.pdf", Content = new MimeContent(new MemoryStream(drawing)), ContentDisposition = new(ContentDisposition.Attachment), ContentTransferEncoding = ContentEncoding.Base64 } };
            using var bytes = new MemoryStream(); first.WriteTo(bytes); await using var session = w.Service.Connect(Mail.Sam);
            key = (await session.SubmitAsync(new(Mail.Sam, "drawings", new("Sam", Mail.Sam), [new("Dana", Mail.Dana)], [new("Priya", Mail.Priya)], [new("Tom", Mail.Tom)], bytes.ToArray(), first.MessageId, null), default)).SentItem!.Value;
        }
        var row = await w.RowAsync(key); var names = Commands.Menu(main, [row]).OfType<MenuItem>().Select(i => i.Header?.ToString()).ToList();
        suite.Check(names.IndexOf("Resend this message…") == names.IndexOf("Recall this message…") + 1 && names.Contains("Resend this message…"), "a sent message offers Resend beside Recall", string.Join(", ", names));
        var last = main.Compose; World.Click(Commands.Menu(main, [row]).OfType<MenuItem>().Single(i => i.Header as string == "Resend this message…")); var v = await main.ComposerAsync(last); await World.SettleAsync(300);
        suite.Equal($"{Mail.Dana}|{Mail.Priya}|{subject}", string.Join("|", v.To.People.Concat(v.Cc.People).Select(p => p.Address).Append(v.SubjectBox.Text)), "the new draft has the same people and exactly the same subject");
        string html = await v.Editor.HtmlAsync(); suite.Check(html.Contains("drawings") && !html.Contains("From:") && !html.Contains("correspo-quote") && !html.Contains("data-signature"), "its text is the sent one, without a quote and without a second signature", html);
        suite.Check(v.Bcc.IsVisible && v.Bcc.People is [{ Address: Mail.Tom }], "a hidden recipient is there, and in sight", string.Join(",", v.Bcc.People));
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "resend-light.png")); w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(200); await World.ShotAsync(main, Path.Combine(suite.Evidence, "resend-dark.png")); w.Desk.Pref.Theme = "Light"; w.Desk.Restyle();
        await v.Editor.TypeAsync("Now with a remark. "); World.Click(v.SendButton); await World.UntilAsync(() => w.Received(Mail.Dana, subject).Count == 2, "the second message", 20);
        var second = w.Held(Mail.Dana, subject).Select(i => MimeMessage.Load(new MemoryStream(i.Mime))).Single(m => m.HtmlBody?.Contains("Now with a remark") == true);
        suite.Check(second.InReplyTo == null && second.References.Count == 0 && second.MessageId != MimeMessage.Load(new MemoryStream(w.Service.Inspect(Mail.Sam).Single(i => i.Key == key).Mime)).MessageId, "it can be changed, and arrives as a message of its own, not as an answer");
        using (var file = new MemoryStream()) { second.Attachments.OfType<MimePart>().Single().Content!.DecodeTo(file); suite.Check(file.ToArray().SequenceEqual(drawing), "with the same file"); }
        suite.Check(w.Received(Mail.Tom, subject).Count == 2 && second.Bcc.Count == 0, "the hidden recipient gets it too, and stays hidden");
        suite.Check(w.Service.Inspect(Mail.Sam).Any(i => i.Key == key && i.Folder.Kind == FolderKind.Sent), "the first message is still in Sent Items");
        var received = await w.RowAsync(w.Service.Inspect(Mail.Sam).First(i => i.Folder.Kind == FolderKind.Inbox).Key);
        suite.Check(!Commands.Menu(main, [received]).OfType<MenuItem>().Any(i => i.Header as string == "Resend this message…") && Commands.Obstacle(w.Desk, MailCommand.Resend, [received]) == "Only messages you sent can be sent again.", "a received message doesn't offer it");
        suite.Equal(0, World.Unhandled.Count, "nothing failed unseen");
    }
}
