using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Correspo.Shell;

/// <summary>
/// Remembers the folder an email lay in when Correspo deleted it, so that it can be put back there. No mail service says so afterwards.
/// It is one small file that is read only when somebody brings an email back. An email stands in it as a number without meaning.
/// </summary>
internal sealed class OldPlaces(string profile, Action<Exception> record)
{
    sealed record Entry(string Account, string Mail, string Folder);
    const int Most = 3000;
    readonly string file = Path.Combine(profile, "deleted-from.jsonl"); readonly SemaphoreSlim turn = new(1, 1);
    static string Number(string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)), 0, 10);

    public Task NoteAsync(IReadOnlyList<(MessageHeader Mail, string Folder)> gone) => ChangeAsync(() =>
    {
        var lines = gone.Where(g => g.Mail.InternetMessageId.Length > 0).Select(g => JsonSerializer.Serialize(new Entry(g.Mail.Key.Account, Number(g.Mail.InternetMessageId), g.Folder))).ToArray();
        if (lines.Length > 0) File.AppendAllLines(file, lines);
        if (new FileInfo(file) is { Exists: true, Length: > 700_000 }) Write(Read().TakeLast(Most));
    });
    /// <summary>The folder an email was deleted from, by its account and its number. The last time counts.</summary>
    public async Task<Func<MessageHeader, string?>> LookAsync()
    {
        var known = new Dictionary<(string, string), string>(); await ChangeAsync(() => { foreach (var e in Read()) known[(e.Account, e.Mail)] = e.Folder; });
        return h => h.InternetMessageId.Length > 0 ? known.GetValueOrDefault((h.Key.Account, Number(h.InternetMessageId))) : null;
    }
    /// <summary>What was remembered for an account that was removed goes with it.</summary>
    public Task ForgetAsync(string account) => ChangeAsync(() => { var all = Read(); var rest = all.Where(e => e.Account != account).ToList(); if (rest.Count == 0) File.Delete(file); else if (rest.Count < all.Count) Write(rest); });

    List<Entry> Read()
    {
        var all = new List<Entry>(); if (!File.Exists(file)) return all;
        // A line that was cut off when the PC lost its power is worth no more than the place of one email.
        foreach (var line in File.ReadLines(file)) try { if (JsonSerializer.Deserialize<Entry>(line) is { Account: not null, Mail: not null, Folder: not null } e) all.Add(e); } catch (JsonException) { }
        return all;
    }
    void Write(IEnumerable<Entry> all) { string part = file + ".part"; File.WriteAllLines(part, all.Select(e => JsonSerializer.Serialize(e))); File.Move(part, file, true); }
    /// <summary>The email itself is deleted or brought back all the same, so nothing here ever stands in its way.</summary>
    async Task ChangeAsync(Action what) { await turn.WaitAsync(); try { await Task.Run(what); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { record(ex); } finally { turn.Release(); } }
}
