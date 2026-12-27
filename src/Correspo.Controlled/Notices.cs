using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using MimeKit;

namespace Correspo.Controlled;

/// <summary>Messages the service writes itself. Each is a real report or reply that any mail client can read.</summary>
static class Notices
{
    const string Machine = "auto-generated";

    static readonly HtmlEncoder Html = HtmlEncoder.Create(UnicodeRanges.All);
    public static string Escape(string text) => Html.Encode(text);

    static MimeMessage Compose(MailAddress from, MailAddress to, string subject, string html, MessageHeader about, string automatic, params IEnumerable<MimeEntity> extra)
    {
        var message = new MimeMessage { Subject = subject, MessageId = $"{Guid.NewGuid():N}@{from.Domain}" };
        message.From.Add(from.ToMailbox());
        message.To.Add(to.ToMailbox());
        if (about.InternetMessageId.Length > 0)
        {
            message.InReplyTo = about.InternetMessageId;
            foreach (var id in about.References.Append(about.InternetMessageId).Distinct()) message.References.Add(id);
        }
        message.Headers.Add("Auto-Submitted", automatic);
        message.Headers.Add("X-Auto-Response-Suppress", "All");
        var body = new MultipartAlternative { new TextPart("plain") { Text = Parsed.PlainText(html).Trim() + "\r\n" }, new TextPart("html") { Text = $"<html><body style=\"font-family:'Segoe UI',sans-serif;font-size:10.5pt\">{html}</body></html>" } };
        var attached = extra.ToList();
        if (attached.Count == 0) message.Body = body;
        else
        {
            Multipart all = attached[0] switch
            {
                MessageDeliveryStatus => new MultipartReport("delivery-status"),
                MessageDispositionNotification => new MultipartReport("disposition-notification"),
                _ => new Multipart("mixed")
            };
            all.Add(body);
            foreach (var part in attached) all.Add(part);
            message.Body = all;
        }
        return message;
    }

    /// <summary>Puts a notice straight into one mailbox.</summary>
    static void Place(Work w, string mailbox, MimeMessage message, ItemKind? kind = null)
    {
        message.Date = w.Now;
        var bytes = message.ToBytes();
        message.Dispose();
        Delivery.Deliver(w, new(mailbox, Mailboxes.AddressOf(w, mailbox), true), Parsed.Read(bytes, kind)!, bytes);
    }

    static void Send(Work w, string mailbox, MailAddress to, MimeMessage message)
    {
        message.Date = w.Now;
        var bytes = message.ToBytes();
        message.Dispose();
        Delivery.Dispatch(w, mailbox, Parsed.Read(bytes)!, bytes, [to], null);
    }

    static MailAddress Postmaster(string mailbox) => new("Mail Delivery", "postmaster@" + Mailboxes.Organisation(mailbox));

    static string Heading(string text, string colour) => $"<p style=\"font-size:14pt;color:{colour}\">{Escape(text)}</p>";
    static string About(MessageHeader original) =>
        $"<p>Subject: {Escape(original.Subject.Length > 0 ? original.Subject : "(no subject)")}<br>Sent: {original.Sent.ToString("d MMMM yyyy HH:mm", CultureInfo.InvariantCulture)}</p>";

    static MessageDeliveryStatus Status(string mailbox, DateTimeOffset arrived, IEnumerable<MailAddress> people, string action, string code)
    {
        var status = new MessageDeliveryStatus();
        status.StatusGroups.Add(new HeaderList { { "Reporting-MTA", "dns; " + Mailboxes.Organisation(mailbox) }, { "Arrival-Date", RawHeaders.Date(arrived) } });
        foreach (var person in people)
            status.StatusGroups.Add(new HeaderList { { "Final-Recipient", "rfc822; " + person.Address }, { "Action", action }, { "Status", code } });
        return status;
    }

    public static void Undeliverable(Work w, string mailbox, Parsed original, byte[] wire, IReadOnlyList<MailAddress> failed)
    {
        var html = Heading("Your message couldn't be delivered", "#A4262C") + $"<p>{(failed.Count == 1 ? "This address wasn't" : "These addresses weren't")} found:</p><ul>"
            + string.Concat(failed.Select(f => $"<li>{Escape(f.ToString())}</li>")) + "</ul><p>Check the spelling, then send the message again.</p>" + About(original.Header);
        var headers = new TextPart("rfc822-headers") { Text = RawHeaders.Text(wire) };
        Place(w, mailbox, Compose(Postmaster(mailbox), Mailboxes.AddressOf(w, mailbox), "Undeliverable: " + original.Header.Subject, html, original.Header, Machine,
            Status(mailbox, w.Now, failed, "failed", "5.1.1"), headers));
    }

    public static void Delivered(Work w, string mailbox, Parsed original, IReadOnlyList<MailAddress> reached)
    {
        var html = Heading("Your message was delivered", "#107C10") + "<ul>" + string.Concat(reached.Select(r => $"<li>{Escape(r.ToString())}</li>")) + "</ul>" + About(original.Header);
        Place(w, mailbox, Compose(Postmaster(mailbox), Mailboxes.AddressOf(w, mailbox), "Delivered: " + original.Header.Subject, html, original.Header, Machine,
            Status(mailbox, w.Now, reached, "delivered", "2.1.5")));
    }

    public static void ReadReceipt(Work w, string reader, MessageHeader original, string to)
    {
        var self = Mailboxes.AddressOf(w, reader);
        var html = $"<p>Your message was read on {w.Now.ToString("d MMMM yyyy 'at' HH:mm 'UTC'", CultureInfo.InvariantCulture)}.</p>" + About(original);
        var notification = new MessageDispositionNotification();
        notification.Fields.Add("Final-Recipient", "rfc822; " + self.Address);
        notification.Fields.Add("Original-Message-ID", $"<{original.InternetMessageId}>");
        notification.Fields.Add("Disposition", "manual-action/MDN-sent-manually; displayed");
        var address = original.From.Same(to) ? original.From : new MailAddress("", to);
        Send(w, reader, address, Compose(self, address, "Read: " + original.Subject, html, original, "auto-replied", notification));
    }

    public static void AutomaticReply(Work w, string mailbox, MessageHeader original, string html) =>
        Send(w, mailbox, original.From, Compose(Mailboxes.AddressOf(w, mailbox), original.From, "Automatic reply: " + original.Subject, html, original, "auto-replied"));

    public static void Forward(Work w, string mailbox, MessageHeader original, byte[] mime, string to)
    {
        // Whatever copy this is, the people it was hidden from learn nothing of a Bcc.
        using var stream = new MemoryStream(RawHeaders.Edit(mime, Delivery.Hidden), false);
        var attached = new MessagePart { Message = MimeMessage.Load(stream), ContentDisposition = new(ContentDisposition.Attachment) };
        var address = new MailAddress("", to);
        Send(w, mailbox, address, Compose(Mailboxes.AddressOf(w, mailbox), address, "FW: " + original.Subject,
            $"<p>Forwarded by a mailbox rule. The original message from {Escape(original.From.ToString())} is attached.</p>", original, "auto-forwarded", attached));
    }

    /// <summary>Sends the message on as it is. A mark for each mailbox it has passed keeps two mailboxes from sending it to each other for ever.</summary>
    public static void Redirect(Work w, string mailbox, byte[] mime, IEnumerable<MailAddress> to)
    {
        const string Passed = "X-Redirected-By-Rule";
        using (var stream = new MemoryStream(mime, false)) if (MimeMessage.Load(stream).Headers.Any(h => h.Field == Passed && h.Value.Trim() == mailbox)) return;
        var wire = RawHeaders.Edit(mime, Delivery.Hidden, (Passed, mailbox));
        Delivery.Dispatch(w, mailbox, Parsed.Read(wire)!, wire, to, null);
    }

    public static void RecallReport(Work w, string mailbox, MessageHeader original, RecallStatus status)
    {
        int recalled = status.Recipients.Count(r => r.Outcome == RecallOutcome.Recalled);
        var rows = string.Concat(status.Recipients.Select(r => $"<tr><td style=\"padding:4px 12px 4px 0\">{Escape(r.Recipient.ToString())}</td><td style=\"padding:4px 12px 4px 0\"><b>{Label(r.Outcome)}</b></td><td>{Escape(r.Reason ?? "")}</td></tr>"));
        var html = Heading("Message Recall Report", "#0F6CBD") + $"<p>Recalled from {recalled} of {status.Recipients.Count} recipients.</p><table>{rows}</table>" + About(original);
        Place(w, mailbox, Compose(Postmaster(mailbox), Mailboxes.AddressOf(w, mailbox), $"Message Recall Report for message [{original.Subject}]", html, original, Machine), ItemKind.RecallReport);
    }

    static string Label(RecallOutcome outcome) => outcome switch
    {
        RecallOutcome.Recalled => "Recalled", RecallOutcome.AlreadyRead => "Already read", RecallOutcome.NotEligible => "Not eligible", RecallOutcome.Pending => "Pending", _ => "Failed"
    };
}

/// <summary>Read receipts. Sent once, only when the reader agrees, and only back to the person who wrote the message.</summary>
static class Receipts
{
    public static string? Wanted(Parsed parsed) =>
        parsed is { ReadReceiptTo: { } to, Automatic: false } && Reserved.Allows(to) && (parsed.Header.From.Same(to) || parsed.Header.Sender?.Same(to) == true) ? to : null;

    public static void Answer(Work w, MessageHeader item, bool send)
    {
        if (w.Text("SELECT receipt FROM item WHERE id=$1", item.Key.Id) is not { } to) return;
        Items.Set(w, item.Key, "receipt", null);
        if (send) w.Then(() => Notices.ReadReceipt(w, item.Key.Account, item, to));
    }
}
