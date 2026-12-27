using System.Globalization;
using System.Text;

namespace Correspo.Controlled;

/// <summary>Generated history for load tests. The same count always gives the same mail. It's all older than the hand-written correspondence.</summary>
static class Bulk
{
    static readonly string[] Senders = ["dana", "marcus", "faisal", "rania", "elif", "ben", "ingrid", "mats", "gareth", "sunita", "leen", "jonas", "omar", "priya", "tom", "nadia"];
    static readonly string[] Clients = ["Cove Energy", "Meridian Bank", "Harbour Logistics", "Solaria Foods", "Tarn Water"];
    static readonly string[] Topics = ["Chapter opener", "Five-year summary", "Risk section", "Governance report", "Remuneration tables", "Notes to the accounts", "Website version", "Cover text", "Index and glossary", "Case study", "Photo captions", "Proof corrections"];
    static readonly string[] ArabicTopics = ["مراجعة الترجمة", "تقرير الحوكمة", "جداول المكافآت", "التقرير المالي"];
    static readonly string[] Sentences =
    [
        "The table on this page still shows last year's figures.", "Please keep the wording exactly as the auditors approved it.", "We can hold the page until Thursday, but not longer.", "The caption and the picture don't belong together.",
        "I've checked the totals twice and they agree with the workbook.", "Could you send the clean version as well?", "The client is happy with the structure and wants a shorter introduction.", "Two paragraphs moved to the next page.",
        "Legal has no comments.", "The Arabic page mirrors correctly now.", "Let's discuss this in the weekly call.", "The spelling of the project name differs between chapters."
    ];
    static readonly string[] ArabicSentences = ["نرجو مراجعة الجدول في الصفحة 14 قبل نهاية الأسبوع.", "تم اعتماد النص كما هو.", "الأرقام مطابقة للنسخة الإنجليزية، ونسبة النمو 12.5%.", "يرجى إرسال النسخة النهائية بصيغة PDF."];

    public static void Fill(Work w, string mailbox, string[] filing, int count)
    {
        var random = new Random(2026);
        var end = w.Now.AddDays(-125);
        var step = TimeSpan.FromDays(600) / count;
        var self = PracticeWorld.Address("sam");
        string inbox = Mailboxes.Folder(w, mailbox, FolderKind.Inbox), sentItems = Mailboxes.Folder(w, mailbox, FolderKind.Sent), archive = Mailboxes.Folder(w, mailbox, FolderKind.Archive);
        var file = Convert.ToBase64String(Files.Make("Proof.pdf"), Base64FormattingOptions.InsertLineBreaks);

        // About twenty-five messages to a subject. Every chain runs alongside many others, and one is far longer than the rest.
        int subjects = Math.Max(1, count / 25), lengthy = Math.Min(count / 4, 140);
        var last = new string?[subjects];
        var first = new string?[subjects];
        for (int i = 0; i < count; i++)
        {
            int s = i % 4 == 1 && i / 4 < lengthy ? 0 : 1 + random.Next(Math.Max(1, subjects - 1));
            if (s >= subjects) s = 0;
            bool arabic = s % 9 == 4, sent = random.Next(100) < 24 && last[s] != null, attached = random.Next(12) == 0;
            var other = PracticeWorld.Address(arabic ? "leen" : Senders[(s * 7 + random.Next(3)) % Senders.Length]);
            var (from, to) = sent ? (self, other) : (other, self);
            var topic = arabic ? ArabicTopics[s % ArabicTopics.Length] : Topics[s % Topics.Length];
            var subject = $"{Clients[s % Clients.Length]} | {(s % 2 == 0 ? "AR25" : "SR25")} | {topic} {s / 12 + 1}";
            var id = $"bulk.{i:00000}@{from.Domain}";
            w.Now = end - step * (count - i);

            var text = new StringBuilder();
            for (int n = 2 + random.Next(6); n > 0; n--) text.Append(arabic ? ArabicSentences[random.Next(ArabicSentences.Length)] : Sentences[random.Next(Sentences.Length)]).Append(n % 3 == 0 ? "\r\n\r\n" : " ");
            var html = $"<html><body><p{(arabic ? " dir=\"rtl\"" : "")}>{text.ToString().TrimEnd().Replace("\r\n\r\n", "</p><p>")}</p><p>{from.Name}</p></body></html>";
            var mime = new StringBuilder(2048);
            mime.Append(CultureInfo.InvariantCulture, $"From: \"{from.Name}\" <{from.Address}>\r\nTo: \"{to.Name}\" <{to.Address}>\r\nSubject: {MimeKit.Utils.Rfc2047.EncodeText(Encoding.UTF8, last[s] == null ? subject : "Re: " + subject) switch { var bytes => Encoding.ASCII.GetString(bytes) }}\r\nDate: {RawHeaders.Date(w.Now)}\r\nMessage-ID: <{id}>\r\n");
            if (last[s] != null) mime.Append(CultureInfo.InvariantCulture, $"In-Reply-To: <{last[s]}>\r\nReferences: <{first[s]}>{(last[s] == first[s] ? "" : $" <{last[s]}>")}\r\n");
            const string Html = "Content-Type: text/html; charset=utf-8\r\nContent-Transfer-Encoding: 8bit\r\n\r\n";
            if (!attached) mime.Append("MIME-Version: 1.0\r\n").Append(Html).Append(html).Append("\r\n");
            else
            {
                var name = $"{Clients[s % Clients.Length].Split(' ')[0]}_proof_{i % 9 + 1}.pdf";
                mime.Append("MIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"=-part\"\r\n\r\n--=-part\r\n").Append(Html).Append(html)
                    .Append(CultureInfo.InvariantCulture, $"\r\n--=-part\r\nContent-Type: application/pdf; name=\"{name}\"\r\nContent-Disposition: attachment; filename=\"{name}\"\r\nContent-Transfer-Encoding: base64\r\n\r\n{file}\r\n--=-part--\r\n");
            }
            var raw = Encoding.UTF8.GetBytes(mime.ToString());
            var folder = sent ? sentItems : random.Next(100) switch { < 82 => inbox, < 92 => archive, var n => filing[n % filing.Length] };
            Items.Add(w, mailbox, folder, raw, Parsed.Read(raw)!, sent ? from.Address : to.Address, unread: !sent && random.Next(100) < 2, outgoing: sent);
            first[s] ??= id;
            last[s] = id;
        }
    }
}
