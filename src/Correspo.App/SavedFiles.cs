using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Correspo.Shell;

/// <summary>What stands between the parts of a name.</summary>
public enum NameGap { Mixed, Underscore, Dash, Space }

/// <summary>What the email a file comes with can add to the name of that file: its date, usually in front, where a folder sorts by it, and its sender at the end. How the date is written is chosen in the preferences.</summary>
internal sealed class Naming
{
    public const string Usual = "yyyyMMdd";
    readonly string gap, last; readonly bool behind;
    public Naming(DateTime date, string sender, Settings? choices = null)
    {
        string pattern = choices?.NameDate is { } p && Fits(p) ? p : Usual; var kind = choices?.NameGap ?? NameGap.Mixed; behind = choices?.NameDateLast == true;
        Date = Written(date, pattern); Sender = Files.SafeName(sender.Length > 48 ? sender[..48] : sender).Trim('.', ' '); (gap, last) = kind switch { NameGap.Underscore => ("_", "_"), NameGap.Dash => (" - ", " - "), NameGap.Space => (" ", " "), _ => (" ", " - ") };
    }
    public string Date { get; }
    public string Sender { get; }
    /// <summary>Asked for every file of a set, where none of them has its name written by hand.</summary>
    public bool Dated, Signed;
    public static Naming? Of(MessageHeader? email, Settings choices) => email == null ? null : new((email.Outgoing ? email.Sent : email.Received).LocalDateTime, email.From.Display, choices);
    /// <summary>A pattern with a day, a month or a year in it, and nothing a file name can't hold.</summary>
    public static bool Fits(string? pattern) => pattern is { Length: > 0 and <= 24 } && pattern.Any(char.IsAsciiLetter) && pattern.All(c => c is 'y' or 'M' or 'd' or ' ' or '-' or '_' or '.' or ',') && Files.SafeName(Written(new(2026, 3, 9), pattern)) == Written(new(2026, 3, 9), pattern);
    // One letter alone would stand for a whole format of its own.
    public static string Written(DateTime date, string pattern) => date.ToString(pattern.Length == 1 ? "%" + pattern : pattern, CultureInfo.InvariantCulture);

    /// <summary>The end that says what kind of file it is. "Cover v1.2" has none.</summary>
    static string End(string name) => Path.GetExtension(name) is { Length: > 1 and <= 10 } e && e.Skip(1).Any(char.IsAsciiLetter) && e.Skip(1).All(char.IsAsciiLetterOrDigit) ? e : "";
    (string Stem, string End, bool Dated, bool Signed) Read(string name)
    {
        string end = End(name), stem = name[..^end.Length], who = last + Sender, front = Date + gap, back = gap + Date; bool signed = Sender.Length > 0 && stem.EndsWith(who, StringComparison.Ordinal); if (signed) stem = stem[..^who.Length];
        bool dated = behind ? stem.EndsWith(back, StringComparison.Ordinal) : stem.StartsWith(front, StringComparison.Ordinal); if (dated) stem = behind ? stem[..^back.Length] : stem[front.Length..]; return (stem, end, dated, signed);
    }
    string Write(string stem, string end, bool dated, bool signed) => (dated && !behind ? Date + gap : "") + stem + (dated && behind ? gap + Date : "") + (signed && Sender.Length > 0 ? last + Sender : "") + end;
    public bool HasDate(string name) => Read(name).Dated;
    public bool HasSender(string name) => Read(name).Signed;
    public string TurnDate(string name) { var (stem, end, dated, signed) = Read(name); return Write(stem, end, !dated, signed); }
    public string TurnSender(string name) { var (stem, end, dated, signed) = Read(name); return Write(stem, end, dated, !signed); }
    public string Apply(string name) { var (stem, end, dated, signed) = Read(name); return Write(stem, end, dated || Dated, signed || Signed); }
}

/// <summary>
/// Remembers which email a saved file came with, for whoever switched that on. The list is one small file in Correspo's own folder that is read only when somebody asks, so it costs no memory.
/// A saved file is known again by four things, one after another: a code without meaning in the mark Windows gives every file from the internet, the number Windows itself keeps for the file, its place together with the moment it was made,
/// and its contents. Between them they outlast a new name, another folder, being edited and being copied. Nothing here ever opens a file to write in it, and looking one up leaves it exactly as it is.
/// </summary>
internal sealed class SavedFiles(string profile, TimeProvider clock, Func<bool> on, Action<Exception> record)
{
    /// <param name="Code">What stands in the mark of the file, or a number of its own for a copy that was recognised later.</param>
    /// <param name="Number">The number of the file on its drive. Null where the drive has none that lasts.</param>
    /// <param name="Born">When the file was made. A program that saves by putting a new file in the place of the old one hands this on.</param>
    internal sealed record Entry(string Code, string Hash, long Size, string? Path, string? Number, long Born, string Account, string Id, string Mail, long At);
    internal enum Clue { Code, Number, Place, Contents }
    internal const int Most = 5000, Room = 4 << 20;
    /// <summary>Larger files are not read through to be compared. The other three clues still hold.</summary>
    internal const long Readable = 200L << 20;
    readonly string file = System.IO.Path.Combine(profile, "saved-files.jsonl");
    readonly SemaphoreSlim turn = new(1, 1);
    internal string Place => file;

    /// <summary>A code for the next file, or null while nothing is to be remembered.</summary>
    public string? Code() => on() ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant() : null;
    internal static bool IsCode(string? code) => code is { Length: 32 } && code.All(char.IsAsciiHexDigitLower);

    /// <summary>Writes down where a file came from. Whatever goes wrong here, the file itself is saved already and stays.</summary>
    /// <param name="path">Null for a file that was handed to another program or dragged away, whose place nobody knows.</param>
    public Task NoteAsync(string? code, string? path, byte[]? bytes, MessageHeader? email) => code == null || email == null || email.Key.IsLocalDraft ? Task.CompletedTask : Task.Run(async () =>
    {
        try
        {
            var (number, born, size) = path == null ? default : Look(path); if (bytes == null && size > Readable) return;
            string hash = Convert.ToHexString(bytes != null ? SHA256.HashData(bytes) : await HashAsync(path!, CancellationToken.None).ConfigureAwait(false));
            await AddAsync(new(code, hash, bytes?.LongLength ?? size, path, number, born, email.Key.Account, email.Key.Id, email.InternetMessageId, clock.GetUtcNow().ToUnixTimeSeconds())).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { record(ex); }
    });
    async Task AddAsync(Entry entry)
    {
        await turn.WaitAsync().ConfigureAwait(false);
        try
        {
            await File.AppendAllTextAsync(file, JsonSerializer.Serialize(entry) + "\n").ConfigureAwait(false);
            if (new FileInfo(file).Length > Room) Write(Read());
        }
        finally { turn.Release(); }
    }
    /// <summary>The newest word on every file, oldest first. A line that was cut off by a power failure is passed over.</summary>
    internal List<Entry> Read()
    {
        if (!File.Exists(file)) return [];
        var all = new Dictionary<string, Entry>();
        foreach (var line in File.ReadLines(file))
            try { if (line.Length > 0 && JsonSerializer.Deserialize<Entry>(line) is { Code: not null, Account: not null, Id: not null } e) { all.Remove(e.Code); all[e.Code] = e; } }
            catch (JsonException) { }
        return [.. all.Values.TakeLast(Most)];
    }
    void Write(IReadOnlyList<Entry> all)
    {
        string part = file + ".part"; File.WriteAllLines(part, all.TakeLast(Most * 4 / 5).Select(e => JsonSerializer.Serialize(e)), new UTF8Encoding(false)); File.Move(part, file, true);
    }

    /// <summary>The email a file came with, by whichever clue still holds.</summary>
    public Task<(Entry Entry, Clue By)?> FindAsync(string path, CancellationToken cancel = default) => Task.Run<(Entry, Clue)?>(async () =>
    {
        List<Entry> all; await turn.WaitAsync(cancel).ConfigureAwait(false); try { all = Read(); } finally { turn.Release(); }
        if (all.Count == 0) return null;
        all.Reverse(); var (number, born, size) = Look(path); string? mark = Mark(path), code = CodeIn(mark);
        if (code != null && all.FirstOrDefault(e => e.Code == code) is { } marked) { await Renewed(marked).ConfigureAwait(false); return (marked, Clue.Code); }
        if (number != null && all.FirstOrDefault(e => e.Number == number) is { } same) { await Renewed(same).ConfigureAwait(false); return (same, Clue.Number); }
        // Another download that took the name brings a mark of its own, and that one has no code of ours.
        if (mark == null && all.FirstOrDefault(e => e.Path != null && e.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && Math.Abs(e.Born - born) < TimeSpan.TicksPerSecond * 2) is { } here) { await Renewed(here).ConfigureAwait(false); return (here, Clue.Place); }
        if (size is 0 or > Readable || all.All(e => e.Size != size)) return null;
        string hash = Convert.ToHexString(await HashAsync(path, cancel).ConfigureAwait(false));
        if (all.FirstOrDefault(e => e.Size == size && e.Hash == hash) is not { } copied) return null;
        await Renewed(copied).ConfigureAwait(false); return (copied, Clue.Contents);

        // Whatever led to it, from now on the file is known by its number and its place too. One with another number is a copy, or was put in the place of the first. It gets a line of its own, so that the first keeps what is known of it.
        async Task Renewed(Entry e)
        {
            if (number != null && all.FirstOrDefault(x => x.Number == number) is { } own) e = own;
            if (e.Path == path && e.Number == number && e.Born == born) return;
            await AddAsync(e with { Code = e.Number == number ? e.Code : Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(), Path = path, Number = number, Born = born }).ConfigureAwait(false);
        }
    }, cancel);

    /// <summary>What was remembered for an account that was removed goes with it.</summary>
    public void Forget(string account) => Change(() => { var all = Read(); var rest = all.Where(e => e.Account != account).ToList(); if (rest.Count == 0) File.Delete(file); else if (rest.Count < all.Count) Write(rest); });
    public void Clear() => Change(() => File.Delete(file));
    void Change(Action what) { turn.Wait(); try { what(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { record(ex); } finally { turn.Release(); } }

    static async Task<byte[]> HashAsync(string path, CancellationToken cancel) { await using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan); return await SHA256.HashDataAsync(s, cancel).ConfigureAwait(false); }
    /// <summary>The mark of a file from the internet, or null when it has none.</summary>
    static string? Mark(string path)
    {
        try { using var s = new FileStream(path + ":Zone.Identifier", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); var b = new byte[4096]; return Encoding.UTF8.GetString(b, 0, s.ReadAtLeast(b, b.Length, false)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return null; }
    }
    internal const string Line = "CorrespoId=";
    internal static string? CodeIn(string? mark) => mark?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(Line, StringComparison.Ordinal)) is { } l && IsCode(l[Line.Length..]) ? l[Line.Length..] : null;

    // ---- What Windows knows of a file --------------------------------------------------------------------------------

    /// <summary>Asks about the file without opening its contents, so one that another program holds, or that lies in the cloud, answers too.</summary>
    internal static (string? Number, long Born, long Size) Look(string path)
    {
        var about = new FileInfo(path); if (!about.Exists) throw new FileNotFoundException("The file is no longer there."); string? number = null;
        string whole = path.Length < 240 || path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        using (var handle = CreateFile(whole, 0x80, 7, 0, 3, 0, 0))
            if (!handle.IsInvalid)
            {
                var system = new char[32];
                // Only these two keep a number for as long as the file lives. On a stick it says where the file lies, and the next one may get the same.
                if (GetVolumeInformationByHandle(handle, null, 0, out _, out _, out _, system, system.Length) && new string(system).TrimEnd('\0') is "NTFS" or "ReFS" && GetFileInformationByHandleEx(handle, 18, out var id, Marshal.SizeOf<FileId>()) && (id.Low | id.High) != 0)
                    number = $"{id.Volume:x}-{id.High:x}-{id.Low:x}";
            }
        return (number, about.CreationTimeUtc.Ticks, about.Length);
    }
    struct FileId { public ulong Volume, Low, High; }
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode)] static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint how, uint flags, nint template);
    [DllImport("kernel32.dll")] static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle file, int kind, out FileId id, int size);
    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", CharSet = CharSet.Unicode)] static extern bool GetVolumeInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, char[]? name, int size, out uint serial, out uint longest, out uint flags, char[] system, int room);
}

/// <summary>"Show its email" in the menu of a file. It is there only while the person wants it, for this person alone, and goes when Correspo is uninstalled.</summary>
internal static class FileMenu
{
    internal const string Name = "Correspo.ShowEmail", Label = "Show its email";
#if CHECKS
    /// <summary>The checks have a corner of the registry to themselves. Without one a build with checks in it writes nothing, or it would change the menus of the PC it runs on.</summary>
    internal static string? Root;
    static string? Classes => Root;
#else
    const string? Classes = @"Software\Classes";
#endif
    static string Key => Classes + @"\*\shell\" + Name;
    /// <summary>A package from the Store writes into a registry of its own that Explorer doesn't see.</summary>
    public static bool Possible => !Updates.FromStore;
    internal static string Command(string program) => $"\"{program}\" {StartOptions.Own}--email-of \"%1\"";

    /// <summary>Puts the entry there, or points it to where Correspo is now.</summary>
    public static void Put(Action<Exception> record) => Do(() =>
    {
        if (Classes == null || !Possible || Environment.ProcessPath is not { } program) return;
        using var key = Registry.CurrentUser.CreateSubKey(Key); using var command = key.CreateSubKey("command");
        if (command.GetValue(null) as string == Command(program) && key.GetValue(null) as string == Label) return;
        key.SetValue(null, Label); key.SetValue("Icon", $"\"{program}\",0"); key.SetValue("MultiSelectModel", "Single"); command.SetValue(null, Command(program));
    }, record);
    public static void Remove(Action<Exception> record) => Do(() => { if (Classes != null) Registry.CurrentUser.DeleteSubKeyTree(Key, false); }, record);
    static void Do(Action what, Action<Exception> record) { try { what(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { record(ex); } }

    /// <summary>Brings up the email a file came with, in a tab, so that the list stays where it is.</summary>
    public static async Task ShowEmailAsync(MainWindow main, string path)
    {
        var desk = main.Desk; string name = PlainMarks.Strip(System.IO.Path.GetFileName(path)); if (!desk.Connected) return;
        await desk.Guard(async () =>
        {
            if (await desk.Saved.FindAsync(path) is not { } found)
            { desk.Say(desk.Pref.FindEmails ? $"Correspo doesn't know which email {name} came with. It knows the files you save from emails since you switched this on." : "Correspo doesn't remember where files came from at the moment. You can switch that on in Preferences.", desk.Pref.FindEmails ? null : "Preferences", desk.Pref.FindEmails ? null : () => Preferences.Open(main, "Reading"), problem: true); return; }
            var mailbox = desk.Work.Mailbox; var email = await mailbox.HeaderAsync(new(found.Entry.Account, found.Entry.Id), desk.Work.Life);
            // An email that was moved can have a new number in its mailbox. The one its sender gave it stays.
            if (email == null && found.Entry.Mail.Length > 0) email = await mailbox.SameAsync(found.Entry.Account, found.Entry.Mail, desk.Work.Life);
            if (email == null) { desk.Say($"The email {name} came with is no longer in your mailbox.", problem: true); return; }
            await main.OpenTabAsync(new(email, "", email.Subject));
        }, $"Could not find the email {name} came with.");
    }
}
