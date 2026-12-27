using System.Globalization;
using System.Text;
using MimeKit;

namespace Correspo.Controlled;

/// <summary>
/// One message of a world script. In the script a thread starts with "== Subject" and a message with
/// "-- from > to, to + cc, cc ! bcc @daysAgo HH:MM ; option; option=value". Without recipients it replies to everyone on the message before it.
/// Today's messages (@0) give the time that has passed since then.
/// </summary>
sealed class Scripted(string subject, int number, string from)
{
    public string Subject { get; set; } = subject;
    public int Number { get; } = number;
    public string From { get; } = from;
    public string[] To { get; set; } = [];
    public string[] Cc { get; set; } = [];
    public string[] Bcc { get; set; } = [];
    public DateTimeOffset When { get; set; }
    public Dictionary<string, string> Options { get; } = [];
    public string Text { get; set; } = "";
    public Scripted? Answers { get; set; }
    public string Id { get; set; } = "";
    public byte[] Mime { get; set; } = [];
    public string? Option(string name) => Options.GetValueOrDefault(name);
    public IEnumerable<string> Files => (Option("file") ?? "").Split('*', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

static class Script
{
    public static readonly TimeSpan Dubai = TimeSpan.FromHours(4);

    /// <param name="home">The letters of the personal account alone, or all the others.</param>
    public static List<Scripted> Load(DateTimeOffset now, bool home)
    {
        List<Scripted> all = [];
        foreach (var name in typeof(Script).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".txt", StringComparison.Ordinal) && n == "personal.txt" == home).Order(StringComparer.Ordinal))
        {
            using var reader = new StreamReader(typeof(Script).Assembly.GetManifestResourceStream(name)!, Encoding.UTF8);
            foreach (var thread in ("\n" + reader.ReadToEnd().Replace("\r", "")).Split("\n== ").Skip(1)) all.AddRange(Thread(thread, now, name[..^4], all.Count));
        }
        return all;
    }

    static List<Scripted> Thread(string source, DateTimeOffset now, string file, int offset)
    {
        var parts = source.Split("\n-- ");
        var subject = parts[0].Trim() is "(blank)" ? "" : parts[0].Trim();
        List<Scripted> letters = [];
        foreach (var part in parts.Skip(1))
        {
            int line = part.IndexOf('\n');
            var letter = Head(part[..(line < 0 ? part.Length : line)], letters, subject, now);
            letter.Text = line < 0 ? "" : part[line..].Trim('\n', ' ');
            letter.Id = $"{file}.{offset + letters.Count + 1:000}@{PracticeWorld.Address(letter.From).Domain}";
            letters.Add(letter);
        }
        // Replies always follow what they answer, and nothing has happened yet that is still to come.
        for (int i = 1; i < letters.Count; i++) if (letters[i].When <= letters[i - 1].When) letters[i].When = letters[i - 1].When.AddMinutes(6);
        var latest = now.AddMinutes(-3);
        for (int i = letters.Count - 1; i >= 0; i--)
        {
            if (letters[i].When > latest) letters[i].When = latest;
            latest = letters[i].When.AddMinutes(-1);
        }
        return letters;
    }

    static Scripted Head(string line, List<Scripted> before, string subject, DateTimeOffset now)
    {
        var options = line.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var (people, time) = options[0].Split('@') is [var a, var b] ? (a.Trim(), b.Split(' ')) : throw new FormatException("No time in: " + line);
        var sides = people.Split('>', StringSplitOptions.TrimEntries);
        var letter = new Scripted(subject, before.Count + 1, sides[0]);
        foreach (var option in options.Skip(1)) letter.Options[option.Split('=')[0]] = option.Contains('=') ? option[(option.IndexOf('=') + 1)..] : "";
        var parent = before.Count == 0 || letter.Option("new") != null ? null : letter.Option("re") is { } n ? before[int.Parse(n, CultureInfo.InvariantCulture) - 1] : before[^1];
        letter.Answers = parent;
        if (sides.Length > 1)
        {
            var hidden = sides[1].Split('!');
            var copied = hidden[0].Split('+');
            letter.To = Names(copied[0]);
            letter.Cc = copied.Length > 1 ? Names(copied[1]) : [];
            letter.Bcc = hidden.Length > 1 ? Names(hidden[1]) : [];
        }
        else if (parent != null)
        {
            letter.To = parent.From == letter.From ? parent.To : [parent.From];
            letter.Cc = [.. (parent.From == letter.From ? parent.Cc : parent.To.Concat(parent.Cc)).Where(p => p != letter.From && !letter.To.Contains(p)).Distinct()];
        }
        else throw new FormatException("No recipients in: " + line);
        if (parent != null) letter.Subject = (letter.Option("fwd") != null ? "Fwd: " : "Re: ") + subject;
        if (letter.Option("subject") is { } own) letter.Subject = own;

        int days = int.Parse(time[0], CultureInfo.InvariantCulture);
        var clock = TimeSpan.ParseExact(time[1], @"hh\:mm", CultureInfo.InvariantCulture);
        var day = now.ToOffset(Dubai).Date.AddDays(-days);
        day = day.DayOfWeek switch { DayOfWeek.Saturday => day.AddDays(-1), DayOfWeek.Sunday => day.AddDays(-2), _ => day };
        letter.When = days == 0 ? now - clock : new DateTimeOffset(day + clock, Dubai);
        return letter;

        static string[] Names(string list) => list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Builds the finished MIME. The body carries the signature and up to three rounds of quoted history.</summary>
    public static byte[] Compose(Scripted letter)
    {
        var from = PracticeWorld.Address(letter.From);
        using var message = new MimeMessage { Subject = letter.Subject, Date = letter.When, MessageId = letter.Id };
        message.From.Add(from.ToMailbox());
        message.To.AddRange(letter.To.Select(p => PracticeWorld.Address(p).ToMailbox()));
        message.Cc.AddRange(letter.Cc.Select(p => PracticeWorld.Address(p).ToMailbox()));
        if (letter.Answers is { } parent)
        {
            message.InReplyTo = parent.Id;
            List<string> chain = [];
            for (var up = parent; up != null; up = up.Answers) chain.Insert(0, up.Id);
            foreach (var id in chain) message.References.Add(id);
        }
        if (letter.Option("high") != null) message.Importance = MessageImportance.High;
        if (letter.Option("low") != null) message.Importance = MessageImportance.Low;
        if ((letter.Option("confidential") != null ? "Company-Confidential" : letter.Option("personal") != null ? "Personal" : letter.Option("private") != null ? "Private" : null) is { } sensitivity)
            message.Headers.Add("Sensitivity", sensitivity);
        if (letter.Option("receipt") != null) message.Headers.Add("Disposition-Notification-To", RawHeaders.Addresses([from]));
        message.Body = Attach(letter, Body(letter, message));
        return message.ToBytes();
    }

    static MimeEntity Body(Scripted letter, MimeMessage message)
    {
        var plain = Letter.PlainText(letter.Text);
        switch (letter.Option("kind"))
        {
            case "plain":
                return new TextPart("plain") { Text = plain + "\n\n" + PracticeWorld.Address(letter.From).Name + PlainQuote(letter.Answers, 2) };
            case "newsletter":
                message.Headers.Add("List-Id", "<" + PracticeWorld.Address(letter.From).Address.Replace('@', '.') + ">");
                message.Headers.Add("List-Unsubscribe", "<https://www.reportcraft.example/unsubscribe>");
                return Both(plain, Letter.Newsletter(PracticeWorld.Address(letter.From).Name, letter.Text));
            case "winmail":
                return new Multipart("mixed") { new TextPart("plain") { Text = plain }, new MimePart("application", "ms-tnef")
                {
                    FileName = "winmail.dat", ContentTransferEncoding = ContentEncoding.Base64,
                    Content = new MimeContent(new MemoryStream(Files.Winmail(letter.Subject, Rtf(letter.Text, PracticeWorld.Address(letter.From).Name), "Board pack wording.docx", Files.Make("Board pack wording.docx"))))
                } };
        }
        var person = PracticeWorld.Who(letter.From);
        bool branded = letter.From == "sam" && letter.Option("short") == null && (letter.Answers == null || letter.Option("branded") != null);
        var pictures = letter.Option("img")?.Split('*') ?? [];
        var html = Fragment(letter, branded ? Letter.Branded(person) : Letter.Signature(person)) + string.Concat(pictures.Select(p => $"<p><img src=\"cid:{Cid(p)}\" width=\"240\" height=\"135\" alt=\"{Notices.Escape(p)}\"></p>"));
        var body = Both(plain + "\n\n" + person.Address.Name + PlainQuote(letter.Answers, 3), html + (letter.Option("noquote") == null ? Quote(letter.Answers, 3) : ""));
        if (!branded && pictures.Length == 0) return body;
        var related = new MultipartRelated { body };
        if (branded)
        {
            related.Add(Picture("logo.png", "logo@northline.example", Files.Logo()));
            related.Add(Picture("divider.png", "divider@northline.example", Files.Divider()));
        }
        foreach (var picture in pictures) related.Add(Picture(picture, Cid(picture), Files.Make(picture)));
        return related;
    }

    static string Cid(string file) => Path.GetFileNameWithoutExtension(file).Replace(' ', '-') + "@inline.example";
    static MultipartAlternative Both(string plain, string html) => [new TextPart("plain") { Text = plain }, new TextPart("html") { Text = Letter.Page(html) }];
    static MimePart Picture(string name, string id, byte[] bytes) => new("image", "png")
    {
        FileName = name, ContentId = id, ContentDisposition = new(ContentDisposition.Inline) { FileName = name }, ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(bytes))
    };

    static string Fragment(Scripted letter, string signature) => Letter.Html(letter.Text)
        .Replace("<p style=\"margin:0 0 8pt 0\">{financials}</p>", Letter.Financials())
        .Replace("<p style=\"margin:0 0 8pt 0\">{cloud}</p>", Letter.CloudLink("Cove AR26 photography", "https://files.northline.example/shared/cove-ar26-photography")) + signature;

    static string Quote(Scripted? letter, int depth) => letter == null || depth == 0 || letter.Option("kind") is "winmail" ? ""
        : Letter.Quote(PracticeWorld.Address(letter.From), letter.When, letter.To.Select(PracticeWorld.Address), letter.Cc.Select(PracticeWorld.Address), letter.Subject,
            Fragment(letter, Letter.Signature(PracticeWorld.Who(letter.From))) + Quote(letter.Answers, depth - 1));

    static string PlainQuote(Scripted? letter, int depth) => letter == null || depth == 0 ? ""
        : $"\n\n________________________________\nFrom: {PracticeWorld.Address(letter.From)}\nSent: {letter.When.ToString("dd MMMM yyyy HH:mm", CultureInfo.InvariantCulture)}\nTo: {string.Join("; ", letter.To.Select(PracticeWorld.Address))}\nSubject: {letter.Subject}\n\n"
            + Letter.PlainText(letter.Text) + PlainQuote(letter.Answers, depth - 1);

    static MimeEntity Attach(Scripted letter, MimeEntity body)
    {
        List<MimeEntity> attached = [];
        foreach (var name in letter.Files)
        {
            var part = new MimePart(ContentType.Parse(Files.ContentType(name))) { ContentDisposition = new(ContentDisposition.Attachment), ContentTransferEncoding = ContentEncoding.Base64, Content = new MimeContent(new MemoryStream(Files.Make(name))) };
            part.FileName = name;
            attached.Add(part);
        }
        if (letter.Option("attach") is { } number)
        {
            var original = letter;
            while (original!.Number != int.Parse(number, CultureInfo.InvariantCulture)) original = original.Answers;
            attached.Add(new MessagePart { Message = MimeMessage.Load(new MemoryStream(original.Mime, false)), ContentDisposition = new(ContentDisposition.Attachment) { FileName = original.Subject.Replace('|', '-').Replace(':', '-') + ".eml" } });
        }
        if (attached.Count == 0) return body;
        var mixed = new Multipart("mixed") { body };
        foreach (var part in attached) mixed.Add(part);
        return mixed;
    }

    /// <summary>Native Outlook Rich Text: a heading, bold, a coloured note, a bulleted list, a table and an Arabic paragraph.</summary>
    static string Rtf(string text, string name)
    {
        static string Encode(string value) => string.Concat(value.Select(c => c is '\\' or '{' or '}' ? "\\" + c : c < 128 ? c.ToString() : $"\\u{(short)c}?"));
        var body = string.Concat(text.Split("\n\n").Select(p => Letter.IsArabic(p) ? $"\\pard\\rtlpar\\qr\\sa120\\f0\\rtlch {Encode(p)}\\ltrch\\par\n" : $"\\pard\\ltrpar\\ql\\sa120\\f0 {Encode(p)}\\par\n"));
        return "{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl{\\f0\\fswiss\\fcharset0 Calibri;}{\\f1\\fnil\\fcharset2 Symbol;}}{\\colortbl;\\red192\\green0\\blue0;\\red15\\green95\\blue102;}\n\\uc1\\fs22 " + body
            + "\\pard\\sa60\\cf2\\b\\fs26 Agreed wording\\b0\\fs22\\cf0\\par\n\\pard\\fi-360\\li720{\\pntext\\f1\\'B7\\tab}{\\*\\pn\\pnlvlblt\\pnf1\\pnindent360{\\pntxtb\\'B7}}Use \\b resilient\\b0 , not \\i robust\\i0\\par\n{\\pntext\\f1\\'B7\\tab}Spell out \\cf1 AED\\cf0  at first mention\\par\n"
            + "\\trowd\\trgaph108\\clbrdrt\\brdrs\\clbrdrb\\brdrs\\cellx3000\\clbrdrt\\brdrs\\clbrdrb\\brdrs\\cellx6000\\pard\\intbl Section\\cell Owner\\cell\\row\\trowd\\trgaph108\\cellx3000\\cellx6000\\pard\\intbl Strategy\\cell Omar\\cell\\row\n\\pard\\sa0 " + Encode(name) + "\\par}";
    }
}
