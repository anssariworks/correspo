using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Correspo.Imap;

/// <summary>
/// What the mail service has no room for, each fact under a key. Every line carries its own checksum and is on the disk before the caller goes on, so a crash can only lose the line it interrupted.
/// Keys that stand for a message are digests, never its id, addresses or text.
/// </summary>
internal sealed class Notes : IDisposable
{
    readonly Lock gate = new();
    readonly Dictionary<string, string> kept = new(StringComparer.Ordinal);
    readonly FileStream file;
    readonly TimeProvider clock;
    long last;

    /// <summary>Notes from before were lost or can't be read in part. For a month, what isn't noted may still have happened. New notes can't be told from lost ones.</summary>
    public bool Incomplete => this[Doubt] is { } since && clock.GetUtcNow() - DateTimeOffset.Parse(since, CultureInfo.InvariantCulture) < Month;
    static readonly TimeSpan Month = TimeSpan.FromDays(30);
    const string Doubt = "doubt", Touching = "touched:";

    public Notes(string path, TimeProvider clock)
    {
        this.clock = clock;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bool found = File.Exists(path), damaged = false;
        var lines = found ? File.ReadAllText(path).Split('\n') : [""];
        // What follows the last line break was being written when the PC stopped. Its writer never went on, so nothing is missing.
        foreach (var line in lines[..^1])
            if (Read(line) is [{ } key, var value]) { if (value == null) kept.Remove(key); else kept[key] = value; }
            else damaged = true;
        if (!found || damaged) kept[Doubt] = clock.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
        last = kept.Where(k => k.Key.StartsWith(Touching, StringComparison.Ordinal)).Select(k => long.Parse(k.Value, CultureInfo.InvariantCulture)).DefaultIfEmpty().Max();
        if (!found || damaged || lines[^1].Length > 0 || lines.Length > 200 + 2 * kept.Count)
        {
            string fresh = path + ".new";
            using (var output = new FileStream(fresh, FileMode.Create, FileAccess.Write)) { foreach (var (key, value) in kept) output.Write(Line(key, value)); output.Flush(true); }
            File.Move(fresh, path, true);
        }
        file = new(path, FileMode.Append, FileAccess.Write, FileShare.Read);
    }

    static string?[]? Read(string line)
    {
        if (line.Length < 10 || line[8] != ' ' || Sum(line[9..]) != line[..8]) return null;
        try { return JsonSerializer.Deserialize<string?[]>(line[9..]) is [not null, _] pair ? pair : null; } catch (JsonException) { return null; }
    }
    static byte[] Line(string key, string? value) { string text = JsonSerializer.Serialize(new[] { key, value }); return Encoding.UTF8.GetBytes(Sum(text) + " " + text + "\n"); }
    static string Sum(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8];

    public string? this[string key]
    {
        get { lock (gate) return kept.GetValueOrDefault(key); }
        set => Write([(key, value)]);
    }

    /// <summary>Notes several facts with one write. Null forgets one.</summary>
    public void Write(IEnumerable<(string Key, string? Value)> facts)
    {
        lock (gate)
        {
            var news = facts.Where(f => kept.GetValueOrDefault(f.Key) != f.Value).ToArray();
            if (news.Length == 0) return;
            try { file.Write(news.SelectMany(f => Line(f.Key, f.Value)).ToArray()); file.Flush(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { throw new MailException(MailError.Invalid, "Correspo couldn't write to its own folder. Check that the disk isn't full.", ex); }
            foreach (var (key, value) in news) if (value == null) kept.Remove(key); else kept[key] = value;
        }
    }

    /// <summary>Notes something that changes how messages look here. The server may see no change in them, so the next sync is told to bring them again.</summary>
    /// <param name="messages">Their keys.</param>
    public void Write(IEnumerable<(string Key, string? Value)> facts, IEnumerable<string> messages)
    {
        lock (gate)
        {
            var news = facts.Where(f => kept.GetValueOrDefault(f.Key) != f.Value).ToArray();
            if (news.Length == 0) return;
            last = Math.Max(last + 1, clock.GetUtcNow().UtcTicks);
            Write(news.Concat(messages.Select(m => (Touching + m, (string?)last.ToString(CultureInfo.InvariantCulture)))));
        }
    }
    public (IReadOnlyList<string> Messages, long Now) Touched(long since) { lock (gate) return ([.. Under(Touching).Where(t => long.Parse(t.Value, CultureInfo.InvariantCulture) > since).Select(t => t.Key)], Math.Max(last, since)); }
    /// <summary>The index has these. The newest stays, because the next one has to be newer.</summary>
    public void Settle(long until) { lock (gate) Write(Under(Touching).Where(t => long.Parse(t.Value, CultureInfo.InvariantCulture) is var at && at <= until && at < last).Select(t => (Touching + t.Key, (string?)null))); }
    public IReadOnlyList<(string Key, string Value)> Under(string prefix) { lock (gate) return [.. kept.Where(k => k.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(k => (k.Key[prefix.Length..], k.Value))]; }

    /// <summary>Stands for a message or token in a key.</summary>
    public static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];

    public void Dispose() { lock (gate) file.Dispose(); }

    // Follow-ups. IMAP keeps a flag and nothing about it.

    static string FlagKey(string messageId) => "flag:" + Digest(messageId);
    /// <summary>The follow-up as Correspo knows it, as long as the flag on the server still agrees.</summary>
    public FollowUp Flag(string messageId, bool flagged)
    {
        var plain = flagged ? new FollowUp(FlagState.Flagged) : FollowUp.None;
        if (this[FlagKey(messageId)] is not { } text) return plain;
        var words = text.Split('|');
        var known = new FollowUp(words[0] == "done" ? FlagState.Complete : FlagState.Flagged, Moment(words[1]), Moment(words[2]));
        return known.State == FlagState.Flagged == flagged ? known : plain;
        static DateTimeOffset? Moment(string text) => text.Length == 0 ? null : DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }
    /// <summary>The note as it stands, to put it back if the server refuses.</summary>
    public (string Key, string? Value) RawFlag(string messageId) => (FlagKey(messageId), this[FlagKey(messageId)]);
    public static string? Text(FollowUp flag) => flag.State == FlagState.None || flag == new FollowUp(FlagState.Flagged) ? null
        : $"{(flag.State == FlagState.Complete ? "done" : "due")}|{flag.Due?.ToString("O", CultureInfo.InvariantCulture)}|{flag.Reminder?.ToString("O", CultureInfo.InvariantCulture)}";
}
