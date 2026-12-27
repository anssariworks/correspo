using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Correspo;

/// <summary>What a message is to the subject folders.</summary>
internal enum Filing
{
    /// <summary>Correspondence. It joins a subject folder or starts one.</summary>
    Mail,
    /// <summary>Somebody's mailbox speaking about an email: an automatic reply, a read receipt, a recall. It goes where that email is and never starts a folder.</summary>
    Notice,
    /// <summary>The same from a mail system: a delivery report, a recall report. Its sender says nothing about where it belongs.</summary>
    Report,
    /// <summary>A meeting message, or mail without a subject. It belongs to no folder.</summary>
    None,
}

/// <summary>Reads subjects: what is a reply or forward prefix, and what the correspondence is actually called.</summary>
public static class SubjectText
{
    /// <summary>
    /// What mail systems write before the subject of the email they speak about. Plain ones count on ordinary mail too. The others
    /// are words that people also begin a subject with, so they count only when the item itself is a receipt or a report.
    /// "Updated:" is left out for that reason. The words of a calendar are here only so that "Cancelled: Flight to Doha" is found under
    /// "Flight to Doha": they are no proof of a meeting. An airline, a bank and a person write them too, so only the kind of the item says that.
    /// </summary>
    static readonly FrozenDictionary<string, (Filing Filing, bool Plain)> notices = new (string Words, Filing Filing, bool Plain)[]
    {
        // What Outlook and Google Calendar write before the title of a meeting.
        ("accepted", Filing.Mail, true), ("declined", Filing.Mail, true), ("tentative", Filing.Mail, true), ("tentatively accepted", Filing.Mail, true),
        ("new time proposed", Filing.Mail, true), ("canceled", Filing.Mail, true), ("cancelled", Filing.Mail, true), ("meeting forward notification", Filing.Mail, true),
        ("updated invitation", Filing.Mail, true), ("updated invitation with note", Filing.Mail, true),
        ("canceled event", Filing.Mail, true), ("cancelled event", Filing.Mail, true), ("canceled event with note", Filing.Mail, true), ("cancelled event with note", Filing.Mail, true),
        ("تم القبول", Filing.Mail, true), ("تم الرفض", Filing.Mail, true), ("مبدئي", Filing.Mail, true), ("تم القبول مبدئيا", Filing.Mail, true),
        ("اقتراح وقت جديد", Filing.Mail, true), ("تم اقتراح وقت جديد", Filing.Mail, true), ("تم الإلغاء", Filing.Mail, true), ("ملغى", Filing.Mail, true),
        ("automatic reply", Filing.Notice, true), ("autoreply", Filing.Notice, true), ("auto-reply", Filing.Notice, true), ("auto reply", Filing.Notice, true),
        ("out of office", Filing.Notice, true), ("out of office autoreply", Filing.Notice, true),
        ("رد تلقائي", Filing.Notice, true), ("الرد التلقائي", Filing.Notice, true), ("خارج المكتب", Filing.Notice, true),
        ("read", Filing.Notice, false), ("not read", Filing.Notice, false), ("recall", Filing.Notice, false),
        ("مقروءة", Filing.Notice, false), ("تمت القراءة", Filing.Notice, false), ("غير مقروءة", Filing.Notice, false), ("لم تتم القراءة", Filing.Notice, false), ("استدعاء", Filing.Notice, false),
        ("undeliverable", Filing.Report, true), ("delivery delayed", Filing.Report, true), ("message recall success", Filing.Report, true), ("message recall failure", Filing.Report, true),
        ("delivered", Filing.Report, false), ("relayed", Filing.Report, false),
        ("غير قابل للتسليم", Filing.Report, true), ("تعذر التسليم", Filing.Report, true), ("تم التسليم", Filing.Report, false), ("تم الترحيل", Filing.Report, false),
    }.ToFrozenDictionary(n => Folding.Fold(n.Words), n => (n.Filing, n.Plain), StringComparer.Ordinal);

    /// <summary>A recall report names its email in brackets instead of after a colon.</summary>
    const string RecallReport = "Message Recall Report for message [";

    /// <summary>
    /// Whether this item belongs to a subject folder, and the subject to file it under. A notice is filed under the subject it speaks
    /// about, without its own prefix. Meeting messages and mail without a subject are filed nowhere.
    /// </summary>
    internal static (Filing Filing, string Subject) Filed(MessageHeader h) => Filed(h.Subject, h.Kind, Own(h));

    /// <param name="own">The account wrote it. Its calendar and its mail system speak through items of their own kind, so plain mail from the account is a person writing.</param>
    internal static (Filing Filing, string Subject) Filed(string subject, ItemKind kind, bool own = false) =>
        Read(subject, kind, own) is (var filing, var about) && filing != Filing.None && Key(about).Length > 0 ? (filing, about) : (Filing.None, "");

    /// <summary>
    /// What the earliest email calls its folder. An email that is itself titled "Cancelled: Friday's workshop" gives all of that.
    /// A reply to an answer or a notice gives what the answer was about, because the answer isn't in the folder.
    /// </summary>
    internal static string Named(MessageHeader h) => Display(Split(h.Subject).Body == 0 ? h.Subject : Read(h.Subject, h.Kind, true).About);

    static bool Own(MessageHeader h) => h.Outgoing || h.Draft;

    /// <summary>What the kind and the opening words make of an item, and the subject it speaks about.</summary>
    static (Filing Filing, string About) Read(string subject, ItemKind kind, bool own)
    {
        if (kind is ItemKind.MeetingRequest or ItemKind.MeetingResponse or ItemKind.MeetingCancelled) return (Filing.None, "");
        var filing = kind switch { ItemKind.ReadReceipt or ItemKind.RecallRequest => Filing.Notice, ItemKind.DeliveryReport or ItemKind.RecallReport => Filing.Report, _ => Filing.Mail };
        int body = Split(subject).Body;
        string about = subject;
        var whole = subject.AsSpan().Trim();
        if (Lead(subject, body) is (var end, var word) && notices.TryGetValue(word, out var known) && (known.Plain || filing != Filing.Mail))
        {
            // "RE: Automatic reply: Budget review" is a person writing about the email. That is mail, and "Budget review" is what it is about.
            if (filing == Filing.Mail && body == 0 && !own) filing = known.Filing;
            about = subject[end..];
            // "Automatic reply: Cancelled: Friday's workshop" answers an email that is filed under "Friday's workshop".
            while (Lead(about, Split(about).Body) is (var next, var more) && notices.TryGetValue(more, out var again) && again.Plain) about = about[next..];
            // An email titled "Accepted:" and nothing more is still mail with a title.
            if (filing == Filing.Mail && Key(about).Length == 0) about = subject;
        }
        else if (whole.StartsWith(RecallReport, StringComparison.OrdinalIgnoreCase) && whole.EndsWith(']'))
        {
            if (filing == Filing.Mail) filing = Filing.Report;
            about = whole[RecallReport.Length..^1].ToString();
        }
        return (filing, about);
    }

    static readonly FrozenSet<string> prefixes = new[]
    {
        "re", "fw", "fwd", "forward", "reply",
        "aw", "antw", "antwort", "wg", "doorst", // German, Dutch
        "sv", "vs", "vb", "vl", // Nordic, Finnish
        "tr", "réf", "rép", "rif", "rv", "res", "resp", "enc", // French, Italian, Spanish, Portuguese
        "odp", "pd", "vá", "atb", "ynt", "ilt", "bls", "trs", // Polish, Hungarian, Latvian, Turkish, Indonesian
        "отв", "ответ", "пересл", "σχετ", "απ", "πρθ", // Russian, Greek
        "رد", "الرد", "إعادة توجيه", "إعادة التوجيه", "إعادة إرسال", "تحويل", "پاسخ", "بازارسال", "جواب", // Arabic, Persian, Urdu
        "השב", "תגובה", "הועבר", "העברה", // Hebrew
        "回复", "回覆", "答复", "答覆", "转发", "轉寄", "轉發", "转寄", "返信", "転送", "회신", "답장", "전달", // Chinese, Japanese, Korean
    }.Select(Folding.Fold).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Grouping key. Subjects with equal keys read the same, but unrelated chains can still share one.</summary>
    public static string Key(string subject) => FoldKey(subject.AsSpan(Split(subject).Body));

    /// <summary>The subject without reply and forward prefixes, in its original spelling.</summary>
    public static string Display(string subject) => Tidy(subject.AsSpan(Split(subject).Body));

    /// <summary>Folds text for searching. Apply it to both sides of a comparison.</summary>
    public static string Normalise(string text) => Folding.Fold(text);

    /// <summary>
    /// <c>Key</c> as above. <c>Topic</c> also drops a lone "R:" or "I:", which may be an Italian prefix or part of the title,
    /// and <c>Letter</c> says which one was dropped. The index decides between the two from the messages themselves.
    /// </summary>
    internal static (string Key, string Topic, string Letter) Parse(string subject)
    {
        var (body, loose, letter) = Split(subject);
        string key = FoldKey(subject.AsSpan(body));
        return (key, loose == body ? key : FoldKey(subject.AsSpan(loose)), letter);
    }

    static (int Body, int Loose, string Letter) Split(string subject)
    {
        int at = 0, count = 0;
        bool certain = false;
        string letter = "";
        while (Prefix(subject, at) is (var end, var word, var counted))
        {
            count++;
            certain |= counted || word.Length > 1;
            letter = word;
            at = end;
        }
        // One single-letter prefix with nothing to back it up stays part of the title.
        return certain || count != 1 ? (at, at, "") : (0, at, letter);
    }

    static (int End, string Word, bool Counted)? Prefix(string subject, int from)
    {
        if (Lead(subject, from) is not (var end, var word)) return null;
        bool counted = false;
        if (word.Length > 2 && word[^1] is ']' or ')' && word.LastIndexOf(word[^1] == ']' ? '[' : '(') is > 0 and var open)
        {
            var number = word.AsSpan(open + 1, word.Length - open - 2).Trim();
            if (number.Length is 0 or > 4 || number.ContainsAnyExceptInRange('0', '9')) return null;
            word = word[..open].TrimEnd();
            counted = true;
        }
        return word is "r" or "i" || prefixes.Contains(word) ? (end, word, counted) : null;
    }

    /// <summary>The folded words before the first colon, when that colon comes early enough to end a prefix.</summary>
    static (int End, string Word)? Lead(string subject, int from)
    {
        int visible = 0;
        for (int i = from; i < subject.Length && visible <= 40; i++)
        {
            char c = subject[i];
            if (c is ':' or '\uFF1A' or '\uFE55' or '\uFE13') return (i + 1, Folding.Fold(subject[from..i]));
            if (!Folding.IsInvisible(c) && !char.IsWhiteSpace(c)) visible++;
        }
        return null;
    }

    static string FoldKey(ReadOnlySpan<char> text)
    {
        char[] sound = Tidy(text).ToCharArray();
        for (int i = 0; i < sound.Length; i++)
        {
            if (char.IsHighSurrogate(sound[i]) && i + 1 < sound.Length && char.IsLowSurrogate(sound[i + 1])) { i++; continue; }
            // Normalize refuses broken surrogates and noncharacters, and mail does contain them.
            if (char.IsSurrogate(sound[i]) || sound[i] is >= '\uFFFE' or (>= '\uFDD0' and <= '\uFDEF')) sound[i] = '\uFFFD';
        }
        var key = new StringBuilder(sound.Length);
        foreach (char c in new string(sound).Normalize(NormalizationForm.FormKC))
            if (char.IsWhiteSpace(c)) { if (key.Length > 0 && key[^1] != ' ') key.Append(' '); }
            else if (!Folding.IsInvisible(c)) key.Append(char.ToLowerInvariant(c));
        return key.ToString().TrimEnd();
    }

    /// <summary>Joins folded header lines, and drops marks left dangling at the ends or able to turn the text around. Harmless marks inside it stay.</summary>
    static string Tidy(ReadOnlySpan<char> text)
    {
        while (text.Length > 0 && IsEdge(text[0])) text = text[1..];
        while (text.Length > 0 && IsEdge(text[^1])) text = text[..^1];
        var tidy = new StringBuilder(text.Length);
        foreach (char c in text)
            if (PlainMarks.Steers(c)) continue;
            else if (!char.IsWhiteSpace(c) && !char.IsControl(c)) tidy.Append(c);
            else if (tidy.Length > 0 && tidy[^1] != ' ') tidy.Append(' ');
        return tidy.ToString();
        static bool IsEdge(char c) => char.IsWhiteSpace(c) || char.IsControl(c) || (c >= 128 && CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format);
    }
}
