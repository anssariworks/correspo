using System.Text;
using Correspo.Graph;
using MimeKit;

namespace Correspo.Verify.GraphMail;

/// <summary>A mailbox in the stand-in, a provider on top of it, and the picture a store would have of it.</summary>
sealed class World : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 3, 18, 8, 30, 0, TimeSpan.Zero);
    public static readonly CancellationToken None = CancellationToken.None;
    public static readonly MailAddress Mira = new("Mira Haddad", "mira@cove.example"), Studio = new("Cove Studio", "studio@cove.example"), Layla = new("Layla Nasser", "layla@beacon.example"),
        Omar = new("Omar Aziz", "omar@meridian.example"), Hidden = new("Hidden Reader", "hidden@quiet.example");
    public static readonly Account Owner = new("m365", "Mira Haddad", Mira, [new(Mira, true), new(Studio) { SharedMailbox = "studio@cove.example" }]);

    public readonly TestClock Clock = new(Start);
    public readonly FakeGraph Graph;
    public readonly TestSignIn SignIn;
    readonly TimeSpan interval;
    readonly string? directory;
    public GraphProvider Provider { get; private set; }

    /// <summary>What a store would show, and how it got there.</summary>
    public readonly Dictionary<string, MessageHeader> View = new(StringComparer.Ordinal);
    public readonly List<string> Removals = [];
    public string? Cursor;
    HashSet<string>? pass;

    /// <param name="interval">How often the provider looks for changes by itself. Hardly ever, unless a check is about that.</param>
    /// <param name="directory">Where the provider keeps what the service won't.</param>
    public World(TimeSpan? interval = null, string? directory = null)
    {
        this.directory = directory;
        Graph = new(Clock);
        SignIn = new(Graph);
        this.interval = interval ?? TimeSpan.FromDays(30);
        Provider = Open();
    }
    GraphProvider Open() => new(Owner, SignIn, Clock, Graph, this.interval, directory);
    /// <summary>The app is closed and started again. Only the cursor and the mailbox itself are left.</summary>
    public async Task RestartAsync() { await Provider.DisposeAsync(); Provider = Open(); }

    /// <summary>Lets time pass whenever everybody is waiting for it.</summary>
    public async Task<T> Run<T>(Task<T> work, double step = 30)
    {
        for (int quiet = 0; !work.IsCompleted;)
        {
            await Task.WhenAny(work, Task.Delay(1));
            quiet = Graph.Idle ? quiet + 1 : 0;
            if (quiet > 1 && !work.IsCompleted) { Clock.Step(TimeSpan.FromSeconds(step)); quiet = 0; }
        }
        return await work;
    }
    public Task Run(Task work) => Run(work.ContinueWith(t => { t.GetAwaiter().GetResult(); return true; }, TaskScheduler.Default));
    public Task Until(Func<bool> done, string what, double minutes = 60) => Run(Task.Run(async () =>
    {
        var end = Clock.GetUtcNow().AddMinutes(minutes);
        while (!done()) { if (Clock.GetUtcNow() > end) throw new TimeoutException("It never came to this: " + what); await Task.Delay(1); }
    }));

    public static MimeMessage Letter(string subject, MailAddress? from = null, MailAddress[]? to = null, string text = "Good morning", Action<MimeMessage>? with = null)
    {
        var message = new MimeMessage { Subject = subject, Body = new TextPart("plain") { Text = text }, Date = new(2026, 3, 17, 9, 0, 0, TimeSpan.FromHours(4)), MessageId = Guid.NewGuid().ToString("N")[..12] + "@post.example" };
        message.From.Add(new MailboxAddress((from ?? Layla).Name, (from ?? Layla).Address));
        foreach (var p in to ?? [Mira]) message.To.Add(new MailboxAddress(p.Name, p.Address));
        with?.Invoke(message);
        return message;
    }
    public static byte[] Bytes(MimeMessage message)
    {
        using var output = new MemoryStream();
        var format = FormatOptions.Default.Clone(); format.NewLineFormat = NewLineFormat.Dos;
        message.WriteTo(format, output);
        return output.ToArray();
    }
    /// <summary>Brings in one message. Each is a minute newer than the one before unless a time is given.</summary>
    public Item Mail(string subject, string folder = "inbox", MailAddress? from = null, MailAddress[]? to = null, string text = "Good morning", DateTimeOffset? at = null, Action<MimeMessage>? mime = null, Action<Item>? with = null, bool draft = false) =>
        Graph.Put(Bytes(Letter(subject, from, to, text, mime)), folder, at ?? Start.AddDays(-1).AddMinutes(++minutes), draft, with);
    int minutes;
    /// <summary>Brings in what a calendar sent. The service keeps its class, gives it a shape of its own and says what kind of meeting message it is.</summary>
    public Item Meeting(string subject, string type, string shape = "eventMessage", string? said = null, string folder = "inbox") => Mail(subject, folder, with: i =>
    {
        i.Extra["String 0x001A"] = "IPM.Schedule.Meeting." + type;
        i.Fields["@odata.type"] = "#microsoft.graph." + shape;
        i.Fields["meetingMessageType"] = said;
    });

    public MessageHeader? Seen(Item item) => View.GetValueOrDefault(item.Lasting);
    public MessageKey Key(Item item) => new(Owner.Id, item.Lasting);

    /// <summary>One sync, taken in the way a store does it: a complete pass drops what it didn't mention only once it is finished.</summary>
    public async Task<List<SyncPage>> SyncAsync(int pages = int.MaxValue)
    {
        List<SyncPage> all = [];
        await Run(Task.Run(async () =>
        {
            await foreach (var page in Provider.SyncAsync(Owner.Id, Cursor, None))
            {
                all.Add(page);
                Take(page);
                if (all.Count == pages) break;
            }
        }));
        return all;
    }
    void Take(SyncPage page)
    {
        if (page.Reset) pass = [];
        foreach (var h in page.Upserts) { View[h.Key.Id] = h; pass?.Add(h.Key.Id); }
        foreach (var (id, kind) in page.Kinds ?? new Dictionary<string, ItemKind>()) if (View.TryGetValue(id, out var h)) View[id] = h with { Kind = kind };
        foreach (var id in page.Removed) { if (View.Remove(id)) Removals.Add(id); pass?.Remove(id); }
        Cursor = page.Cursor;
        if (page.More || pass == null) return;
        foreach (var id in View.Keys.Except(pass).ToArray()) { View.Remove(id); Removals.Add(id); }
        pass = null;
    }
    /// <summary>Whether the picture is what the mailbox holds, message by message, in the right folder and with the right read state.</summary>
    public string? Wrong()
    {
        var real = Graph.Locked(() => Graph.Items.Where(i => Graph.Places.Any(p => p.Id == i.Folder) && !i.Extra.Keys.Any(k => k.EndsWith("CorrespoToken")) | !i.Draft).ToDictionary(i => i.Lasting));
        var lines = new StringBuilder();
        foreach (var id in real.Keys.Except(View.Keys)) lines.Append($"missing {real[id].Subject}; ");
        foreach (var id in View.Keys.Except(real.Keys)) lines.Append($"left over {View[id].Subject}; ");
        foreach (var (id, i) in real) if (View.TryGetValue(id, out var h) && (h.FolderId != i.Folder || h.Unread == i.Read && !i.Draft)) lines.Append($"{i.Subject} in {h.FolderId} instead of {i.Folder}, unread {h.Unread}; ");
        return lines.Length == 0 ? null : lines.ToString();
    }

    public async Task<ItemResult[]> ApplyAsync(MailChange change) => [.. await Run(Provider.ApplyAsync(change, None))];
    public async Task<MailException?> Fails(Func<Task> work)
    {
        try { await Run(Task.Run(work)); return null; }
        catch (MailException ex) { return ex; }
    }

    public async ValueTask DisposeAsync() => await Provider.DisposeAsync();
}
