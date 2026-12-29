using Correspo.Formats;
using Correspo.Verify.ImapFakes;
using MimeKit;

namespace Correspo.Verify;

/// <summary>A large message on an ordinary mail server opens with its text, and its files stay there until they are wanted.</summary>
sealed class ImapTextChecks : IChecks
{
    public string Area => "Imap text first";
    public int Minimum => 24;
    static readonly MessageFormats formats = new();
    static byte[] Noise(int seed, int size) { var bytes = new byte[size]; new Random(seed).NextBytes(bytes); return bytes; }

    static byte[] Letter(string subject, MimeEntity body)
    {
        var message = new MimeMessage { Subject = subject, Body = body, MessageId = ImapWorld.Id(subject) }; message.From.Add(new MailboxAddress("Lena Ortiz", "lena@cove.example")); message.To.Add(new MailboxAddress("Mira Chen", "mira@cove.example"));
        using var bytes = new MemoryStream(); var format = FormatOptions.Default.Clone(); format.NewLineFormat = NewLineFormat.Dos; message.WriteTo(format, bytes); return bytes.ToArray();
    }
    static MimeEntity Rich(string? html, string? plain, int file)
    {
        var body = new BodyBuilder { HtmlBody = html, TextBody = plain }; var picture = body.LinkedResources.Add("image001.png", Noise(1, 4001), new ContentType("image", "png")); picture.ContentId = "image001.png@01DC0000.00000001"; if (file > 0) body.Attachments.Add("Überblick & Plan.pdf", Noise(2, file)); return body.ToMessageBody();
    }

    public async Task RunAsync(Suite s)
    {
        await using var w = new ImapWorld(s, "text", new Traits()); int minute = 0;
        void Put(string subject, byte[] bytes) => w.Server.Mail.Deliver("INBOX", bytes, ImapWorld.Day.AddMinutes(++minute));
        const string Html = "<html><body><p>Grüße from the <b>quay</b></p><img src=\"cid:image001.png@01DC0000.00000001\"></body></html>";
        Put("Rich", Letter("Rich", Rich(Html, "plain form", 600_001))); Put("Small", Letter("Small", Rich(Html, "plain form", 2_000)));
        Put("Words", Letter("Words", new Multipart("mixed") { new TextPart("plain") { Text = "Dear Mira,\r\n  two spaces\r\n> quoted" }, new MimePart("application", "zip") { FileName = "all.zip", ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(Noise(3, 500_000))) } }));
        var latin = new TextPart("html"); latin.SetText("iso-8859-1", "<p>Café</p>"); Put("Latin", Letter("Latin", new Multipart("mixed") { latin, new MimePart("application", "zip") { FileName = "all.zip", ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(Noise(3, 500_000))) } }));
        var inner = new MimeMessage { Subject = "Earlier: offer", Body = new TextPart("plain") { Text = "the offer" } }; inner.From.Add(new MailboxAddress("Omar", "omar@reef.example"));
        Put("Carrier", Letter("Carrier", new Multipart("mixed") { new TextPart("html") { Text = "<p>see below</p>" }, new MessagePart { Message = inner }, new MimePart("application", "zip") { FileName = "all.zip", ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(Noise(3, 500_000))) } }));
        var invitation = new TextPart("calendar") { Text = "BEGIN:VCALENDAR\r\nMETHOD:REQUEST\r\nEND:VCALENDAR" }; Put("Invitation", Letter("Invitation", new Multipart("mixed") { new MultipartAlternative { new TextPart("html") { Text = "<p>come</p>" }, invitation }, new MimePart("application", "zip") { FileName = "all.zip", ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(Noise(3, 500_000))) } }));
        Put("Two texts", Letter("Two texts", new Multipart("mixed") { new TextPart("html") { Text = "<p>first</p>" }, new MimePart("application", "zip") { FileName = "all.zip", ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(Noise(3, 500_000))) }, new TextPart("html") { Text = "<p>second</p>" } }));
        Put("Blank page", Letter("Blank page", new Multipart("mixed") { new MultipartAlternative { new TextPart("plain") { Text = "The words" }, new TextPart("html") { Text = "<html><body><p>&nbsp;</p></body></html>" } }, new MimePart("application", "zip") { FileName = "all.zip", ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(Noise(3, 500_000))) } }));
        await w.SyncAsync(); w.Server.ClearLog();

        static string Told(MessageContent c) => string.Join("; ", c.Attachments.OrderBy(a => a.Name, StringComparer.Ordinal).Select(a => $"{a.Name} {a.ContentType} {a.Inline} {a.ContentId} {a.Kind}"));
        foreach (string subject in (string[])["Rich", "Words", "Latin", "Carrier"])
        {
            var key = w.Key(subject); w.Server.ClearLog(); var text = await w.Provider.TextAsync(key, true, default); s.Check(text.Mime == null && w.Server.Said("BODY.PEEK[]") == 0, $"{subject}: the text comes without the complete message", string.Join(" | ", w.Server.Log.Where(l => l.Contains("FETCH"))));
            var whole = await w.Provider.ContentAsync(key, default); MessageContent one = formats.Read(key, text), two = formats.Read(key, whole);
            s.Check(one.Html == two.Html && one.Text.Trim() == two.Text.Trim() && one.Native == two.Native, $"{subject}: it reads the same either way", $"{one.Native} {two.Native}\n{one.Html}\n{two.Html}\n{one.Text}\n{two.Text}"); s.Equal(Told(two), Told(one), $"{subject}: its files have the same names and places");
            bool same = true, near = true; w.Server.ClearLog(); foreach (var file in one.Attachments) { var bytes = await w.Provider.AttachmentAsync(key, file.Id, default); var known = formats.Attachment(whole, two.Attachments.Single(a => a.Name == file.Name).Id)!; same &= file.Kind == AttachmentKind.Message ? MimeMessage.Load(new MemoryStream(bytes)).Subject == MimeMessage.Load(new MemoryStream(known)).Subject : bytes.AsSpan().SequenceEqual(known); near &= file.Kind == AttachmentKind.Message || Math.Abs(file.Size - known.Length) <= 200; }
            s.Check(same && w.Server.Said("BODY.PEEK[]") == 0, $"{subject}: each file is fetched by itself, byte for byte"); s.Check(near, $"{subject}: and its size is told beforehand", string.Join(", ", one.Attachments.Select(a => a.Size)));
        }
        foreach (string subject in (string[])["Small", "Invitation", "Two texts", "Blank page"]) s.Check((await w.Provider.TextAsync(w.Key(subject), true, default)).Mime != null, $"{subject}: read whole");
        s.Equal(MailError.NotFound, (await ImapChecks.Trouble(() => w.Provider.TextAsync(new("mira", "INBOX|1000|999"), true, default)))?.Error, "a message that isn't there");
        s.Check(w.Server.Said("\\Seen") == 0 && w.Server.Said("BODY[") == 0, "nothing was marked as read by reading it");
    }
}
