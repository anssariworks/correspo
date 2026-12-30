using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Correspo.SignIn;

namespace Correspo.Shell;

/// <summary>
/// Keeps the settings, the signatures and the list of accounts in one file in the user's documents, for a new PC or for the day something goes wrong. It is written again a moment after something in it changed, and never otherwise.
/// No password, no token and no mail is in it. The secret of a Google registration is left out as well.
/// </summary>
sealed class KeptSettings(Desk desk)
{
    internal sealed record Box(string Id, MailService Service, string Address, string Name, string User, bool Browser, string? Brand, ServerAddress? Incoming, ServerAddress? Outgoing, IReadOnlyList<MailAddress>? Also);
    internal sealed record Picture(string Name, string Type, string? ContentId, byte[] Bytes);
    internal sealed record Sign(string Id, string Name, string Html, IReadOnlyList<Picture>? Pictures);
    /// <param name="Id">Which Correspo wrote it. Another one never writes over it.</param>
    /// <param name="Sum">Of everything but the date, so that the same settings are not written twice.</param>
    internal sealed record Kept(string About, DateTimeOffset Written, string Pc, string Version, string Id, string Sum, JsonObject Settings, IReadOnlyList<Box> Accounts, IReadOnlyList<Sign> Signatures, IReadOnlyList<string> Company, CalendarState? Calendar, Registration? Microsoft, Registration? Personal);

    const string Begins = "Correspo settings", Says = "The settings, signatures and accounts of Correspo. There are no passwords and no mail in this file. Correspo can bring them back under Preferences > Accounts.";
    internal const long Largest = 64L << 20; const int Most = 200;
    internal static TimeSpan Wait = TimeSpan.FromSeconds(4);
    static readonly JsonSerializerOptions json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    /// <summary>What belongs to one PC, one window or one moment.</summary>
    static readonly string[] here = [nameof(Settings.W), nameof(Settings.H), nameof(Settings.Maximized), nameof(Settings.Places), nameof(Settings.OpenDrafts), nameof(Settings.Mailbox), nameof(Settings.Welcomed), nameof(Settings.PausedUntil), nameof(Settings.FileId), nameof(Settings.Told)];
#if CHECKS
    /// <summary>The checks have a folder of their own. Without one a build with checks in it keeps no such file, or it would write into the documents of whoever runs it.</summary>
    internal static string? Documents;
    static string? Folder(Desk _) => Documents;
#else
    // A Correspo with a data folder of its own, as for a trial, leaves the usual file alone.
    static string? Folder(Desk desk) => desk.Profile != StartOptions.DefaultProfile ? desk.Profile : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } documents ? Path.Combine(documents, "Correspo") : null;
#endif
    readonly SemaphoreSlim turn = new(1, 1);
    int asked, tries; string? last;
    string Aside => Path.Combine(desk.Profile, "settings-to-bring.json");

    public string? Place => Folder(desk) is { } f ? Path.Combine(f, $"{Begins} ({Files.SafeName(Environment.MachineName)}{(Updates.FromStore ? ", Store" : "")}).json") : null;
    /// <summary>Why the file could not be written the last time, in words for the user.</summary>
    public string? Problem { get; private set; }

    // ---- Writing -----------------------------------------------------------------------------------------------------

    /// <summary>Something in it may have changed. Several changes in a row are written once.</summary>
    public void Soon()
    {
        if (Place == null || !desk.Pref.KeepSettings) return;
        if (Application.Current?.Dispatcher is { } ui && !ui.CheckAccess()) { ui.InvokeAsync(Soon); return; }
        _ = LaterAsync(++asked);
    }
    async Task LaterAsync(int mine) { await Task.Delay(Wait); if (mine == asked) await WriteAsync(); }

    internal async Task<bool> WriteAsync()
    {
        // The practice mailbox has nothing to keep, and until there is an account the file may still be the one somebody wants back.
        if (Place is not { } place || !desk.Pref.KeepSettings || !desk.Connected || !desk.Work.Own || File.Exists(Aside)) return false;
        await turn.WaitAsync();
        try
        {
            var work = desk.Work; var pref = desk.Pref; pref.FileId ??= Guid.NewGuid().ToString("N"); string id = pref.FileId;
            var settings = JsonSerializer.SerializeToNode(pref)!.AsObject(); foreach (var name in here) settings.Remove(name);
            var accounts = desk.Accounts.All.Select(a => new Box(a.Id, a.Service, a.Address, a.Name, a.User, a.Browser, a.Brand, a.Incoming, a.Outgoing, a.Also)).ToList(); if (accounts.Count == 0) return false;
            var signs = new List<Sign>();
            foreach (var s in await work.Drafts.SignaturesAsync(work.Life)) { var pictures = new List<Picture>(); foreach (var p in s.Images) pictures.Add(new(p.Name, p.ContentType, p.ContentId, await work.Drafts.ReadAsync(p, work.Life))); signs.Add(new(s.Id, s.Name, s.Html, pictures)); }
            var state = CalendarState.Load(Path.Combine(work.Root, "calendar.json")); state.Reminders = []; state.Checked = default;
            var kept = new Kept(Says, default, Environment.MachineName, typeof(KeptSettings).Assembly.GetName().Version?.ToString(3) ?? "", id, "", settings, accounts, signs, desk.Company.Texts, state, Mine(false), Mine(true));
            Registration? Mine(bool personal) => desk.Registrations.Own(MailService.Microsoft, personal) && desk.Registrations.For(MailService.Microsoft, personal) is { } r ? r with { Secret = null } : null;
            var now = desk.Clock.GetLocalNow();
            bool wrote = await Task.Run(() =>
            {
                string sum = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(kept, json))); if (sum == last && File.Exists(place)) return false;
                if (File.Exists(place)) { var there = Head(place); if (there is { } h && h.Id == id) { if (h.Sum == sum) { last = sum; return false; } } else if (!StepAside(place, now)) throw new IOException("There is a file of another Correspo in its place, and it could not be moved."); }
                Directory.CreateDirectory(Path.GetDirectoryName(place)!); string part = place + ".new"; File.WriteAllBytes(part, JsonSerializer.SerializeToUtf8Bytes(kept with { Written = now, Sum = sum }, json)); File.Move(part, place, true); last = sum; return true;
            });
            Problem = null; tries = 0; if (wrote) desk.Remember(); return wrote;
        }
        catch (OperationCanceledException) { return false; }
        catch (ObjectDisposedException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MailException or JsonException or NotSupportedException or Microsoft.Data.Sqlite.SqliteException) { if (Problem != ex.Message) desk.Record(ex); Problem = ex.Message; Again(); return false; }
        finally { turn.Release(); }
    }
    /// <summary>A virus scanner or a program that copies files to the internet can hold it for a moment. It is tried again a few times, further and further apart, and after that with the next change.</summary>
    async void Again()
    {
        if (++tries > 5) { tries = 0; return; } int mine = asked; await Task.Delay(Wait * (4 << tries)); if (mine == asked) await WriteAsync();
    }
    /// <summary>A file this Correspo didn't write is from before Windows or Correspo was set up again. It gets the date in its name and stays.</summary>
    static bool StepAside(string place, DateTimeOffset now)
    {
        string stem = place[..^".json".Length] + $", kept {now:yyyy-MM-dd}";
        for (int i = 1; i <= 20; i++) { string to = stem + (i == 1 ? "" : $" {i}") + ".json"; if (File.Exists(to)) continue; File.Move(place, to); return true; }
        return false;
    }
    static (string Id, string Sum)? Head(string path)
    {
        try { using var f = File.OpenRead(path); using var d = JsonDocument.Parse(f); return d.RootElement is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("Id", out var i) && r.TryGetProperty("Sum", out var s) ? (i.GetString() ?? "", s.GetString() ?? "") : null; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    // ---- Bringing back -----------------------------------------------------------------------------------------------

    /// <exception cref="MailException">It isn't such a file, or it is damaged. Nothing was changed.</exception>
    internal static async Task<Kept> ReadAsync(string path)
    {
        if (new FileInfo(path).Length > Largest) throw new MailException(MailError.TooLarge, "The file is too large to be Correspo's settings.");
        try
        {
            var kept = await Task.Run(() => JsonSerializer.Deserialize<Kept>(File.ReadAllBytes(path), json)); if (kept is not { Settings: not null, Id.Length: > 0 }) throw new MailException(MailError.Invalid, "This isn't a file with the settings of Correspo.");
            var boxes = (kept.Accounts ?? []).Where(b => b is { Id: not null, Address: not null, Name: not null, User: not null } && Enum.IsDefined(b.Service) && AccountId(b.Id) && System.Net.Mail.MailAddress.TryCreate(b.Address, out _)).DistinctBy(b => b.Id).DistinctBy(b => b.Address, StringComparer.OrdinalIgnoreCase).Take(Most).ToList();
            return kept with { Accounts = boxes, Signatures = [.. (kept.Signatures ?? []).Where(s => s is { Id.Length: > 0 and < 400, Name: not null, Html: not null }).Take(Most)], Company = [.. (kept.Company ?? []).Where(c => c != null).Take(Most)], Pc = kept.Pc ?? "" };
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException) { throw new MailException(MailError.Invalid, "This file isn't complete, or it isn't one with the settings of Correspo.", ex); }
    }
    static bool AccountId(string id) => id.Length == 12 && id.All(char.IsAsciiHexDigitLower);
    /// <summary>The newest file that can be read, for a Correspo that starts for the first time.</summary>
    internal async Task<Kept?> FoundAsync()
    {
        if (Folder(desk) is not { } folder) return null;
        try
        {
            if (!Directory.Exists(folder)) return null;
            foreach (var file in new DirectoryInfo(folder).GetFiles(Begins + " (*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(10))
                try { var kept = await ReadAsync(file.FullName); if (kept.Accounts.Count > 0) return kept; } catch (Exception ex) when (ex is MailException or IOException or UnauthorizedAccessException) { desk.Record(ex); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { desk.Record(ex); }
        return null;
    }
    /// <summary>What is in it, in words. The server of an account is named where it isn't one Correspo knows, because that server gets the password.</summary>
    internal static string Describe(Kept k)
    {
        var parts = new List<string>(); if (k.Accounts.Count > 0) parts.Add(Plural(k.Accounts.Count, "account")); int signs = k.Signatures.Count + k.Company.Count; if (signs > 0) parts.Add(Plural(signs, "signature")); parts.Add("your settings");
        string all = string.Join(", ", parts.SkipLast(1)) + (parts.Count > 1 ? " and " : "") + parts[^1];
        var lines = k.Accounts.Select(b => "•  " + b.Address + (Foreign(b) is { } server ? $", on the server{(server.Contains(' ') ? "s" : "")} {server}" : ""));
        return $"{all}, from {k.Written.LocalDateTime:d MMMM yyyy}{(k.Pc.Length > 0 && k.Pc != Environment.MachineName ? $" on the PC {k.Pc}" : "")}.\n\n{string.Join("\n", lines)}\n\nPasswords are not in the file, so each account asks you to sign in once.";
    }
    /// <summary>A name proves nothing: only the servers themselves say whether they are those of a service Correspo knows.</summary>
    static string? Foreign(Box b) => b.Browser || b.Incoming == null || KnownServices.Of(Made(b, b.Id)) is { Incoming: { } a, Outgoing: { } z } && Same(a, b.Incoming) && (b.Outgoing == null || Same(z, b.Outgoing)) ? null : string.Join(" and ", new[] { b.Incoming.Host, b.Outgoing?.Host }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase));
    static bool Same(ServerAddress known, ServerAddress named) => known.Host.Equals(named.Host, StringComparison.OrdinalIgnoreCase) && (named.Security != Security.None || known.Security == Security.None);
    static MailAccount Made(Box b, string id) => new(id, b.Service, b.Address, b.Name, b.User, b.Browser) { Brand = b.Brand, Incoming = b.Incoming, Outgoing = b.Outgoing, Also = b.Also ?? [] };

    /// <summary>Takes over what is in the file. The accounts come without a sign-in, and what belongs into the mailbox itself waits until that is open.</summary>
    /// <returns>The mailbox to open, or null when the file brought no account and there was none.</returns>
    internal async Task<string?> BringAsync(Kept kept)
    {
        asked++;
        // An account that is here already keeps its number, and one whose number is taken gets another.
        string text = JsonSerializer.Serialize(kept, json); var fresh = new List<MailAccount>();
        foreach (var b in kept.Accounts)
        {
            string id = desk.Accounts.ByAddress(b.Address) is { } known ? known.Id : desk.Accounts.Find(b.Id) == null ? b.Id : AccountBook.NewId(); if (id != b.Id) text = text.Replace(b.Id, id, StringComparison.Ordinal);
            if (desk.Accounts.Find(id) == null) fresh.Add(Made(b, id) with { Added = desk.Clock.GetUtcNow() });
        }
        kept = JsonSerializer.Deserialize<Kept>(text, json)!;
        await Task.Run(() => { Directory.CreateDirectory(desk.Profile); string part = Aside + ".new"; File.WriteAllText(part, text); File.Move(part, Aside, true); });
        foreach (var (r, personal) in new[] { (kept.Microsoft, false), (kept.Personal, true) }) if (r != null && !desk.Registrations.Own(MailService.Microsoft, personal)) try { desk.Registrations.Save(MailService.Microsoft, r with { Secret = null }, personal); } catch (MailException ex) { desk.Record(ex); }
        foreach (var c in kept.Company ?? []) try { desk.Company.AddText(c); } catch (MailException ex) { desk.Record(ex); }
        foreach (var a in fresh) desk.Accounts.Save(a);
        var next = Settings.Of(kept.Settings.ToJsonString()) ?? new(); next.FileId = kept.Id; next.Welcomed = desk.Accounts.All.Count > 0 || desk.Pref.Welcomed; desk.Adopt(next);
        return desk.Accounts.All is { Count: > 0 } all ? all.Count > 1 ? Workspace.Together : Workspace.KindOf(all[0].Id) : null;
    }
    /// <summary>Puts the signatures and the choices of the calendar into the mailbox they belong to, once it is open. Whatever goes wrong here, that mailbox opens.</summary>
    /// <returns>What could not be brought, in words for the user, or null.</returns>
    internal async Task<string?> TakeInAsync(Workspace work)
    {
        if (!work.Own || !File.Exists(Aside)) return null;
        try
        {
            int left = 0; var mine = await work.Drafts.SignaturesAsync(work.Life);
            var kept = await ReadAsync(Aside); string calendar = Path.Combine(work.Root, "calendar.json"); if (kept.Calendar is { } state && !File.Exists(calendar)) state.Save(calendar);
            foreach (var s in kept.Signatures)
            {
                var images = new List<DraftAttachment>();
                foreach (var p in (s.Pictures ?? []).Take(40)) if (p?.Bytes is { Length: > 0 and <= SignatureImport.LargestPicture } b && SignatureImport.Kind(b) is { } type) images.Add(await work.Drafts.AttachBytesAsync(Files.SafeName(p.Name ?? "picture"), type, b, true, p.ContentId ?? SignatureImport.NewId(), work.Life));
                left += (s.Pictures?.Count ?? 0) - images.Count;
                string html = await Task.Run(() => SignatureImport.Clean(work.Formats, s.Html)), name = s.Name.Length > 80 ? s.Name[..80] : s.Name, id = s.Id;
                // One that was changed here since then stays as it is, and the one from the file stands beside it.
                if (mine.FirstOrDefault(m => m.Id == s.Id) is { } here) { if (here.Html == html) continue; id = Guid.NewGuid().ToString("N"); name = $"{(name.Length > 60 ? name[..60] : name)} (from the file)"; if (mine.Any(m => m.Name == name && m.Html == html)) continue; }
                await work.Drafts.SaveSignatureAsync(new(id, name, html, SignatureImport.Used(html, images)), work.Life);
            }
            File.Delete(Aside); return left > 0 ? $"{Plural(left, "picture")} of a signature could not be used." : null;
        }
        // A disk that is full or a file that is held says nothing against what is in it. It is tried again at the next start.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or MailException { Error: not (MailError.Invalid or MailError.TooLarge) }) { desk.Record(ex); return "The signatures could not be stored yet. Correspo tries it again when you start it the next time."; }
        // A file that can't be used would be tried again at every start.
        catch (MailException ex) { desk.Record(ex); try { File.Move(Aside, Aside + ".unreadable", true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { desk.Record(e); } return "The signatures in the file could not be used."; }
    }

    /// <summary>The question on a first start, when there is a file. True when the settings are back.</summary>
    internal async Task<bool> OfferAsync(FrameWindow window, Kept kept)
    {
        if (Dialog.Ask(window, "Bring your settings back?", "Correspo found its settings file on this PC: " + Describe(kept), "Bring them back", "Start fresh") != 0) return false;
        return await desk.Guard(async () => await BringAsync(kept), "The settings could not be brought back.") && desk.Pref.Welcomed;
    }
}
