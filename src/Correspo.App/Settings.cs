using System.Text.Json;

namespace Correspo.Shell;

public enum MarkRead { WhenLeaving, AfterDelay, Never }
public enum ReadReceipts { Ask, Always, Never }

/// <summary>One position in the mail view. Back and Forward restore all of it.</summary>
/// <param name="Apart">The open email isn't in this list, for example one in Deleted Items beside the rest of its correspondence.</param>
public sealed record Place(ListScope Scope, BoxFilter Filter = BoxFilter.All, MessageKey? Selected = null, double ListOffset = 0, double ReaderOffset = 0, string Query = "", string QueryScope = "All", bool Apart = false, string? Account = null);

public sealed record SignatureDefaults(string? New = null, string? Reply = null)
{
    public string? For(ComposeMode mode) => mode switch { ComposeMode.New => New, ComposeMode.Resend => null, _ => Reply };
    public SignatureDefaults Without(string id) => new(New == id ? null : New, Reply == id ? null : Reply);
}

/// <summary>How the open email stands out in the list.</summary>
public enum OpenLook { Outlined, Filled, Shaded }

/// <summary>What Correspo shows when it opens.</summary>
public enum StartWith { Inbox, LastPlace }

public sealed class Settings
{
    public string Theme { get; set; } = "System";
    public string CustomMain { get; set; } = "#242830";
    public string Palette { get; set; } = Shell.Palette.FirstAccent;
    public string Custom { get; set; } = "#0D7497";
    public bool Rounded { get; set; } = true;
    public bool PanelOutlines { get; set; }
    public bool Compact { get; set; }
    public bool Animations { get; set; } = true;
    public double ScrollSpeed { get; set; } = 1;
    /// <summary>Wheel turns glide instead of jumping. Still when animations are off.</summary>
    public bool SmoothScrolling { get; set; } = true;
    /// <summary>What the reader shows while an email's text is on its way.</summary>
    public WaitLook Waiting { get; set; }
    public OpenLook Open { get; set; }
    public bool Collapse { get; set; }
    /// <summary>The strip of accounts is put away. It counts only where there are two or more.</summary>
    public bool AccountsHidden { get; set; }
    /// <summary>Names the user gave their accounts, by account.</summary>
    public Dictionary<string, string> AccountNames { get; set; } = [];
    public double SidebarWidth { get; set; } = 300;
    public double ListWidth { get; set; } = 376;
    public bool FoldersOpen { get; set; }
    public SubjectOrder SubjectOrder { get; set; }
    /// <summary>Subjects without mail for half a year stand together in one row at the end of the list.</summary>
    public bool GatherQuiet { get; set; } = true;
    public string Mailbox { get; set; } = "practice";
    /// <summary>The introduction was seen or skipped, and a mailbox chosen.</summary>
    public bool Welcomed { get; set; }
    /// <summary>Back and Forward buttons in the command bar. The mouse's own back and forward buttons work either way.</summary>
    public bool ShowBackForward { get; set; }
    /// <summary>Which defaults the file was written with. 0.1.0 wrote none and ignores this, so it can still read the file.</summary>
    public int Version { get; set; }
    public const int Current = 2;

    /// <summary>Correspo starts with what came in, or where it was closed.</summary>
    public StartWith StartWith { get; set; }
    public MarkRead MarkRead { get; set; }
    public int MarkReadSeconds { get; set; } = 3;
    /// <summary>What happens when a sender asks to know that a message was read.</summary>
    public ReadReceipts ReadReceipts { get; set; }
    public bool DarkMessages { get; set; } = true;
    public double ReaderZoom { get; set; } = 1;
    /// <summary>Pictures from the internet are loaded with the message, except in junk mail. The owner asked for this on 22 December 2026.</summary>
    public bool AutoPictures { get; set; } = true;
    /// <summary>Senders whose remote pictures the user chose to load while AutoPictures is off.</summary>
    public List<string> TrustedImages { get; set; } = [];

    public string Font { get; set; } = "Aptos";
    public double FontSize { get; set; } = 12;
    /// <summary>Enter leaves a little space instead of going to the very next line.</summary>
    public bool ParagraphGap { get; set; }
    /// <summary>The signatures messages start with, as "mailbox|account". An entry without an account speaks for every account that has none of its own.</summary>
    public Dictionary<string, SignatureDefaults> Signatures { get; set; } = [];
    /// <summary>The one choice for all mailboxes that earlier versions kept. The desk moves it into Signatures.</summary>
    public string? NewSignature { get; set; }
    public string? ReplySignature { get; set; }
    /// <summary>The practice owner's signature is set up once. After that it is the user's to change or delete.</summary>
    public bool PracticeSigned { get; set; }
    /// <summary>Seconds a sent message waits in the Outbox, still cancellable.</summary>
    public int HoldSeconds { get; set; } = 5;
    /// <summary>Correspo sends scheduled mail itself, also for an account whose service would keep it until then.</summary>
    public bool ScheduleHere { get; set; }
    /// <summary>Null until the user answers Outlook's question about using Ctrl+Enter to send.</summary>
    public bool? CtrlEnterSends { get; set; }
    public PasteMode Paste { get; set; } = PasteMode.KeepSource;
    /// <summary>Grey words after the caret, learned on this PC from the user's own sent mail. Off also means that nothing is learned.</summary>
    public bool SuggestWords { get; set; } = true;
    /// <summary>Sentences, the days and "I" begin with a capital while the user writes.</summary>
    public bool Capitals { get; set; } = true;
    /// <summary>Common slips of the keyboard are put right while the user writes.</summary>
    public bool FixMistakes { get; set; } = true;
    /// <summary>Likely slips of grammar get a line under them.</summary>
    public bool MarkGrammar { get; set; } = true;
    /// <summary>Whether new drafts are kept in the mailbox too.</summary>
    public bool DraftsOnline { get; set; } = true;
    public bool ConfirmPermanentDelete { get; set; } = true;
    public bool Notifications { get; set; } = true;
    /// <summary>Megabytes that copies of mail may take on this PC, and the days after which they are cleared all the same. 0 days: only when the room is full.</summary>
    public int CopiesRoom { get; set; } = Copies.Usual;
    public int CopiesDays { get; set; }
    /// <summary>An installed Correspo looks for a newer version by itself.</summary>
    public bool AutoUpdates { get; set; } = true;

    public Dictionary<string, Place> Places { get; set; } = [];
    public Dictionary<string, List<Guid>> OpenDrafts { get; set; } = [];
    /// <summary>Pinned mail folders as "account|folder", per mailbox.</summary>
    public Dictionary<string, List<string>> Favourites { get; set; } = [];
    public bool Maximized { get; set; }
    public double W { get; set; } = 1480;
    public double H { get; set; } = 900;

    static readonly JsonSerializerOptions json = new() { WriteIndented = true };
    public static Settings Load(string file)
    {
        Settings s;
        try { s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file), json) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // Keep the unreadable file beside the new one instead of silently losing the choices in it.
            try { File.Copy(file, file + ".unreadable", true); } catch (IOException) { }
            // Somebody whose choices were lost still knows Correspo.
            return new() { Welcomed = true };
        }
        // 0.1.0 stored dark messages as off only because that was its default, never as a choice anyone made.
        if (s.Version < 2) s.DarkMessages = true;
        s.Version = Current;
        (s.Palette, s.Custom) = Shell.Palette.Named(Shell.Palette.Choices, s.Palette, s.Custom); (s.Theme, s.CustomMain) = Shell.Palette.Named(Shell.Palette.Bases, s.Theme, s.CustomMain);
        s.SidebarWidth = Math.Clamp(Finite(s.SidebarWidth, 300), 190, 520);
        s.ListWidth = Math.Clamp(Finite(s.ListWidth, 376), 280, 720);
        s.ScrollSpeed = Math.Clamp(Finite(s.ScrollSpeed, 1), .2, 3);
        s.ReaderZoom = Math.Clamp(Finite(s.ReaderZoom, 1), .5, 3);
        s.FontSize = Math.Clamp(Finite(s.FontSize, 12), 6, 72);
        s.HoldSeconds = Math.Clamp(s.HoldSeconds, 0, 120);
        s.MarkReadSeconds = Math.Clamp(s.MarkReadSeconds, 0, 120);
        if (!Copies.Rooms.Contains(s.CopiesRoom)) s.CopiesRoom = Copies.Usual; if (!Copies.Ages.Contains(s.CopiesDays)) s.CopiesDays = 0;
        s.W = Math.Clamp(Finite(s.W, 1480), 720, 10000); s.H = Math.Clamp(Finite(s.H, 900), 460, 10000);
        s.Places ??= []; s.OpenDrafts ??= []; s.Favourites ??= []; s.TrustedImages ??= []; s.TrustedImages.RemoveAll(string.IsNullOrWhiteSpace); s.Signatures ??= [];
        foreach (var bad in s.Signatures.Where(p => p.Value == null).Select(p => p.Key).ToArray()) s.Signatures.Remove(bad);
        foreach (var bad in s.Places.Where(p => p.Value?.Scope == null).Select(p => p.Key).ToArray()) s.Places.Remove(bad);
        return s;
    }
    public SignatureDefaults SignedBy(string mailbox, string account) => Signatures.GetValueOrDefault(mailbox + "|" + account) ?? Signatures.GetValueOrDefault(mailbox + "|") ?? new();
    /// <summary>An account that was removed leaves nothing of itself here.</summary>
    /// <summary>What was kept for accounts that were opened one at a time goes over to the mailbox of all of them.</summary>
    public void Join(IEnumerable<string> accounts)
    {
        const string all = Workspace.Together;
        foreach (string id in accounts)
        {
            string kind = Workspace.KindOf(id);
            if (Places.Remove(kind, out var place)) Places.TryAdd(all, place);
            if (OpenDrafts.Remove(kind, out var drafts)) OpenDrafts[all] = [.. (OpenDrafts.GetValueOrDefault(all) ?? []).Union(drafts)];
            if (Favourites.Remove(kind, out var pins)) Favourites[all] = [.. (Favourites.GetValueOrDefault(all) ?? []).Union(pins)];
            // A choice without an account was made for the only one there was.
            foreach (var key in Signatures.Keys.Where(k => k.StartsWith(kind + "|", StringComparison.Ordinal)).OrderByDescending(k => k.Length).ToArray())
                if (Signatures.Remove(key, out var signs)) Signatures.TryAdd(all + "|" + (key.Length > kind.Length + 1 ? key[(kind.Length + 1)..] : id), signs);
            if (Mailbox == kind) Mailbox = all;
        }
    }
    /// <summary>Everything that was kept about one account.</summary>
    public void ForgetAccount(string id)
    {
        Forget(Workspace.KindOf(id)); AccountNames.Remove(id); Signatures.Remove(Workspace.Together + "|" + id);
        if (Favourites.TryGetValue(Workspace.Together, out var pins)) pins.RemoveAll(p => p.StartsWith(id + "|", StringComparison.Ordinal));
        if (Places.TryGetValue(Workspace.Together, out var place) && (place.Account == id || place.Scope.Account == id)) Places.Remove(Workspace.Together);
    }
    public void Forget(string mailbox)
    {
        Places.Remove(mailbox); OpenDrafts.Remove(mailbox); Favourites.Remove(mailbox);
        foreach (var key in Signatures.Keys.Where(k => k.StartsWith(mailbox + "|", StringComparison.Ordinal)).ToArray()) Signatures.Remove(key);
        if (Mailbox == mailbox) Mailbox = "practice";
    }
    static double Finite(double v, double fallback) => double.IsFinite(v) ? v : fallback;
    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Version = Current;
        var tmp = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, json));
        File.Move(tmp, file, true);
    }
    public Settings Clone() => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(this, json), json)!;
}
