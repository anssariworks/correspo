using System.Text.Json;

namespace Correspo.Shell;

/// <summary>A file on an event that isn't in the calendar yet. Its bytes lie in the event's own folder under <paramref name="Stored"/>.</summary>
public sealed record KeptFile(string Name, string Type, long Size, string Stored);

/// <summary>
/// An event as it stands in its window. Written while somebody types, so it survives a crash or a forced close, and kept as a draft when they ask for that.
/// A draft is on this PC only and invites nobody.
/// </summary>
public sealed record UnsavedEvent(CalendarEvent Before, CalendarEvent Now, SeriesScope Scope, string Required, string Optional, DateTimeOffset At)
{
    const string Draft = ".draft.json";
    /// <summary>The event is in the calendar, and this is what was changed in it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Known => Before.Uid.Length > 0;
    /// <summary>The same changes, made to the event as it is now. Where the same was changed elsewhere too, they stay as they are, and sending them asks.</summary>
    public UnsavedEvent On(CalendarEvent now) => EventChanges.Clash(Before, Now, now) != EventPart.None ? this : this with { Before = now with { Files = Before.Files }, Now = EventChanges.Onto(Before, Now, now) };
    public string Rooms { get; init; } = "";
    public IReadOnlyList<KeptFile> Added { get; init; } = [];

    static string Folder(Workspace work) => Path.Combine(work.Root, "events");
    /// <summary>Deletes what is kept of an account's events, in a mailbox that isn't open.</summary>
    public static void Forget(string root, string account)
    {
        if (Path.Combine(root, "events") is var folder && !Directory.Exists(folder)) return;
        foreach (var path in Directory.GetFiles(folder, "*.json").Where(p => Read(p)?.Now.Account == account))
            foreach (var part in new[] { path, Path.Combine(folder, Path.GetFileName(path).Split('.')[0]) })
                Try(() => { if (Directory.Exists(part)) Directory.Delete(part, true); else System.IO.File.Delete(part); });
    }
    static string Files(Workspace work, Guid id) => Path.Combine(Folder(work), id.ToString("N"));
    static string File(Workspace work, Guid id, bool draft) => Files(work, id) + (draft ? Draft : ".json");
    public void Write(Workspace work, Guid id, bool draft = false)
    {
        Directory.CreateDirectory(Folder(work)); var path = File(work, id, draft);
        System.IO.File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this)); System.IO.File.Move(path + ".tmp", path, true);
    }
    static UnsavedEvent? Read(string path)
    {
        try { return JsonSerializer.Deserialize<UnsavedEvent>(System.IO.File.ReadAllText(path)) is { Now: not null, Before: not null, Added: not null } e ? e : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    /// <summary>Lets go of what was kept in case of a crash. A draft stays, with the files it has.</summary>
    public static void Forget(Workspace work, Guid id)
    {
        Try(() => System.IO.File.Delete(File(work, id, false)));
        if (!Directory.Exists(Files(work, id))) return;
        if (!System.IO.File.Exists(File(work, id, true))) { Try(() => Directory.Delete(Files(work, id), true)); return; }
        // A draft that can't be read now may be readable later, and then it needs its files.
        if (Read(File(work, id, true)) is not { } draft) return;
        foreach (var path in Directory.EnumerateFiles(Files(work, id)).Where(p => !draft.Added.Any(f => f.Stored == Path.GetFileName(p))).ToList()) Try(() => System.IO.File.Delete(path));
    }
    public static void Discard(Workspace work, Guid id) { Try(() => System.IO.File.Delete(File(work, id, true))); Forget(work, id); }
    static void Try(Action act) { try { act(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    public static List<(Guid Id, UnsavedEvent Event)> All(Workspace work, bool drafts = false)
    {
        var found = new List<(Guid, UnsavedEvent)>(); if (!Directory.Exists(Folder(work))) return found;
        foreach (var path in Directory.EnumerateFiles(Folder(work), drafts ? "*" + Draft : "*.json"))
            if (Guid.TryParse(Path.GetFileName(path)[..^(drafts ? Draft : ".json").Length], out var id) && Read(path) is { } e) found.Add((id, e));
        return found;
    }

    /// <summary>Copies a file at once, so what is sent later is what was attached, wherever the original has gone since.</summary>
    public static async Task<KeptFile> TakeAsync(Workspace work, Guid id, string name, Func<Stream> open, long most, CancellationToken cancel)
    {
        Directory.CreateDirectory(Files(work, id)); string stored = Guid.NewGuid().ToString("N"), path = Path.Combine(Files(work, id), stored);
        try
        {
            await using var from = open(); await using var to = System.IO.File.Create(path); var piece = new byte[1 << 20]; long size = 0;
            for (int n; (n = await from.ReadAsync(piece, cancel)) > 0;)
            {
                if ((size += n) > most) throw new MailException(MailError.TooLarge, $"A file on an event can have up to {most >> 20} MB.");
                await to.WriteAsync(piece.AsMemory(0, n), cancel);
            }
            return new(name, MimeKit.MimeTypes.GetMimeType(name), size, stored);
        }
        catch { Try(() => System.IO.File.Delete(path)); throw; }
    }
    public static EventFile Open(Workspace work, Guid id, KeptFile f) => new("", f.Name, f.Type, f.Size) { Open = () => System.IO.File.OpenRead(Path.Combine(Files(work, id), f.Stored)) };
}
