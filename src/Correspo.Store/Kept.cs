using System.IO.Compression;
using System.Security.Cryptography;

namespace Correspo;

/// <summary>
/// The readable form of the newest mail on this PC, so that it opens at once and without the service. Files aren't part of it, only their names.
/// The pictures inside the text are, and each of them is there once, however many replies repeat it. All of it can be fetched again, so losing it does no harm.
/// </summary>
internal static partial class Kept
{
    /// <summary>Goes up when emails are read in a better way than before. What was kept in an older form is fetched again.</summary>
    const int Form = 2;
    public const long Budget = 600L << 20;
    /// <summary>A picture beyond this is a file in all but name.</summary>
    public const int LargestPicture = 6 << 20;

    /// <param name="Id">0 when the index doesn't know the message.</param>
    /// <param name="Whole">An invitation, an answer to one or a report. What makes it one stands beside its text, so it is asked for as a whole from the start.</param>
    public readonly record struct Found(long Id, long Edition, MessageContent? Content, bool Whole);

    public static Found Read(Db db, MessageKey key)
    {
        var (id, edition, data) = db.All("SELECT m.id, m.edition, k.data FROM message m JOIN account a ON a.id = m.account LEFT JOIN kept k ON k.id = m.id AND k.form = $3 WHERE a.name=$1 AND m.item=$2",
            r => (r.GetInt64(0), r.GetInt64(1), r.IsDBNull(2) ? null : (byte[])r.GetValue(2)), key.Account, key.Id, Form).FirstOrDefault();
        var kept = data == null ? null : Unpack(data) is { } content ? content with { Key = key } : null;
        return new(id, edition, kept, kept == null && id != 0 && db.Text("SELECT json FROM header WHERE id=$1", id) is { } header && Headers.Parse<MessageHeader>(header).Kind != ItemKind.Mail);
    }

    /// <summary>Only what belongs to the present state of the message, and nothing that was incomplete.</summary>
    public static void Save(Db db, long id, long edition, MessageContent content, IReadOnlyDictionary<string, byte[]>? pictures)
    {
        if (id == 0 || content.Problem != null || db.Number("SELECT count(*) FROM message WHERE id=$1 AND edition=$2 AND draft=0", id, edition) == 0) return;
        Drop(db, id);
        var data = Pack(content);
        var shown = content.Attachments.Where(a => a.Inline).ToArray();
        db.Run("INSERT INTO kept(id, form, size, pictures, data) VALUES($1, $2, $3, $4, $5)", id, Form, data.Length, shown.Length, data);
        foreach (var picture in shown)
            if (pictures?.GetValueOrDefault(picture.Id) is { } bytes) Save(db, id, edition, picture, bytes);
            // What an earlier message of the chain brought is there already.
            else if (Mark(picture) is { } mark && db.Number("SELECT coalesce(max(picture), 0) FROM shown WHERE mark=$1", mark) is > 0 and var known) db.Run("INSERT OR REPLACE INTO shown(message, part, picture, mark) VALUES($1, $2, $3, $4)", id, picture.Id, known, mark);
    }

    /// <summary>
    /// Outlook and Gmail make up a new name for every picture somebody puts into an email, and every reply that repeats the picture repeats its name. With the same size as well, it is the same picture.
    /// So the banners of a long chain are recognised in a new reply before anything is fetched. A name that a program uses again and again, such as "qrcode", says nothing: the next ticket has another code under it.
    /// </summary>
    static string? Mark(AttachmentInfo picture) => picture is { ContentId: { } name, Size: > 0 } && Unique().IsMatch(name) ? name + "|" + picture.Size.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:image\d{3}\.\w{3,4}@[0-9A-F]{8}\.[0-9A-F]{8}|ii_[0-9a-z]{8,}(?:@\S+)?|[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}(?:@\S+)?)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Unique();

    public static void Save(Db db, long id, long edition, AttachmentInfo info, byte[] bytes)
    {
        if (bytes.Length is 0 or > LargestPicture || db.Number("SELECT count(*) FROM kept k JOIN message m ON m.id = k.id WHERE k.id=$1 AND m.edition=$2", id, edition) == 0) return;
        var hash = SHA256.HashData(bytes);
        long picture = db.Number("SELECT id FROM picture WHERE hash=$1", hash);
        if (picture == 0) picture = db.Number("INSERT INTO picture(hash, size, data) VALUES($1, $2, $3) RETURNING id", hash, bytes.Length, bytes);
        db.Run("INSERT OR REPLACE INTO shown(message, part, picture, mark) VALUES($1, $2, $3, $4)", id, info.Id, picture, Mark(info));
    }

    /// <summary>The pictures of a text that have to be fetched.</summary>
    public static AttachmentInfo[] Absent(Db db, MessageKey key, MessageContent content)
    {
        var there = db.All("SELECT s.part FROM message m JOIN account a ON a.id = m.account JOIN shown s ON s.message = m.id WHERE a.name=$1 AND m.item=$2", r => r.GetString(0), key.Account, key.Id).ToHashSet();
        return [.. content.Attachments.Where(a => a.Inline && a.Size <= LargestPicture && !there.Contains(a.Id) && !(Mark(a) is { } mark && db.Number("SELECT count(*) FROM shown WHERE mark=$1", mark) > 0))];
    }

    public static byte[]? Picture(Db db, MessageKey key, AttachmentInfo info) => db.All("""
        SELECT p.data FROM message m JOIN account a ON a.id = m.account JOIN shown s ON s.message = m.id JOIN picture p ON p.id = s.picture WHERE a.name=$1 AND m.item=$2 AND s.part=$3
        """, r => (byte[])r.GetValue(0), key.Account, key.Id, info.Id).FirstOrDefault()
        ?? (Mark(info) is { } mark ? db.All("SELECT p.data FROM shown s JOIN picture p ON p.id = s.picture WHERE s.mark=$1 LIMIT 1", r => (byte[])r.GetValue(0), mark).FirstOrDefault() : null);

    public static void Drop(Db db, long id)
    {
        db.Run("DELETE FROM kept WHERE id=$1", id);
        var pictures = db.All("SELECT DISTINCT picture FROM shown WHERE message=$1", r => r.GetInt64(0), id);
        if (pictures.Count == 0) return;
        db.Run("DELETE FROM shown WHERE message=$1", id);
        foreach (long picture in pictures) db.Run("DELETE FROM picture WHERE id=$1 AND NOT EXISTS (SELECT 1 FROM shown WHERE picture=$1)", picture);
    }

    public static long Size(Db db) => db.Number("SELECT coalesce(sum(size), 0) FROM kept") + db.Number("SELECT coalesce(sum(size), 0) FROM picture");

    /// <summary>Mail from before this moment finds no room any more. The least value while there is some.</summary>
    public static long Floor(Db db, long budget) => Size(db) < budget ? long.MinValue : db.Number("SELECT coalesce(min(m.date), 0) FROM kept k JOIN message m ON m.id = k.id");

    public static void Clear(Db db) => db.Script("DELETE FROM kept; DELETE FROM shown; DELETE FROM picture;");
    /// <summary>Mail from before a moment. What nobody has a date for stays.</summary>
    public static void Before(Db db, long moment) { foreach (long id in db.All("SELECT k.id FROM kept k JOIN message m ON m.id = k.id WHERE m.date < $1", r => r.GetInt64(0), moment)) Drop(db, id); }

    /// <summary>The oldest mail makes room.</summary>
    public static void Trim(Db db, long budget)
    {
        if (Size(db) <= budget) return;
        foreach (long id in db.All("SELECT k.id FROM kept k LEFT JOIN message m ON m.id = k.id ORDER BY m.date", r => r.GetInt64(0)))
        {
            Drop(db, id);
            if (Size(db) <= budget * 9 / 10) return;
        }
    }

    /// <summary>Emails kept here whose files nobody has compared with what the service says, the newest first.</summary>
    public static List<(long Id, long Edition, MessageContent Content)> Unlooked(Db db, int limit) => [.. db.All("""
        SELECT m.id, m.edition, k.data FROM kept k JOIN message m ON m.id = k.id LEFT JOIN enclosed e ON e.id = k.id WHERE k.form = $2 AND m.draft = 0 AND e.id IS NULL ORDER BY m.date DESC LIMIT $1
        """, r => (r.GetInt64(0), r.GetInt64(1), (byte[])r.GetValue(2)), limit, Form).Select(k => (k.Item1, k.Item2, Unpack(k.Item3) ?? new MessageContent { Key = default }))];

    /// <summary>The newest messages that were read for the search before their readable form was kept.</summary>
    /// <param name="before">Goes back in time from one question to the next, so nothing is asked for twice.</param>
    public static List<(Waiting Item, long Date)> Missing(Db db, long before, int limit) => db.All("""
        SELECT m.id, m.edition, a.name, m.item, m.date FROM message m JOIN account a ON a.id = m.account LEFT JOIN kept k ON k.id = m.id AND k.form = $3
        WHERE m.date < $1 AND m.indexed=1 AND m.gone=0 AND m.draft=0 AND m.zone<>2 AND k.id IS NULL ORDER BY m.date DESC, m.id DESC LIMIT $2
        """, r => (new Waiting(r.GetInt64(0), r.GetInt64(1), new(r.GetString(2), r.GetString(3))), r.GetInt64(4)), before, limit, Form);

    /// <summary>Kept messages since a moment that lack one of their pictures, newest first.</summary>
    public static List<MessageKey> Bare(Db db, long since) => db.All("""
        SELECT a.name, m.item FROM message m JOIN account a ON a.id = m.account JOIN kept k ON k.id = m.id
        WHERE m.date >= $1 AND m.gone=0 AND m.zone=0 AND k.pictures > (SELECT count(*) FROM shown WHERE message = m.id) ORDER BY m.date DESC LIMIT 300
        """, r => new MessageKey(r.GetString(0), r.GetString(1)), since);

    static byte[] Pack(MessageContent content)
    {
        using var packed = new MemoryStream();
        using (var brotli = new BrotliStream(packed, new BrotliCompressionOptions { Quality = 4 })) brotli.Write(System.Text.Encoding.UTF8.GetBytes(Headers.Write(content)));
        return packed.ToArray();
    }
    static MessageContent? Unpack(byte[] data)
    {
        try
        {
            using var brotli = new BrotliStream(new MemoryStream(data), CompressionMode.Decompress); using var text = new StreamReader(brotli, System.Text.Encoding.UTF8);
            return Headers.Parse<MessageContent>(text.ReadToEnd());
        }
        // It can be fetched again.
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or System.Text.Json.JsonException) { return null; }
    }
}

/// <summary>Work that several ask for at the same moment is done once. It stops when nobody waits for it any more.</summary>
internal sealed class Shared<TKey, T> where TKey : notnull
{
    sealed class Run { public required Task<T> Task; public required CancellationTokenSource Stop; public int Waiting; }
    readonly Dictionary<TKey, Run> runs = [];

    public async Task<T> AskAsync(TKey key, Func<CancellationToken, Task<T>> work, CancellationToken cancel)
    {
        Run run;
        lock (runs)
        {
            if (!runs.TryGetValue(key, out run!) || run.Stop.IsCancellationRequested) { var stop = new CancellationTokenSource(); runs[key] = run = new() { Stop = stop, Task = Task.Run(() => work(stop.Token), CancellationToken.None) }; }
            run.Waiting++;
        }
        try { return await run.Task.LetGo().WaitAsync(cancel).ConfigureAwait(false); }
        finally
        {
            bool last; lock (runs) { last = --run.Waiting == 0; if (last && runs.TryGetValue(key, out var now) && now == run) runs.Remove(key); }
            if (last && !run.Task.IsCompleted) { run.Stop.Cancel(); _ = run.Task.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); }
        }
    }
}
