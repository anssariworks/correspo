using System.Text;
using Correspo.Controlled;
using MimeKit;

namespace Correspo.Verify;

sealed class LabClock(DateTimeOffset start) : TimeProvider
{
    long ticks = start.UtcTicks;
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
    public void Advance(TimeSpan by) => Interlocked.Add(ref ticks, by.Ticks);
    public void Set(DateTimeOffset moment) => Interlocked.Exchange(ref ticks, moment.UtcTicks);
}

/// <summary>A small world for precise checks: three colleagues and a shared desk at north.example, two outsiders at south.example.</summary>
sealed class ControlledLab : IAsyncDisposable
{
    public const string Ann = "ann@north.example", Bob = "bob@north.example", Cat = "cat@north.example", Desk = "desk@north.example", Eve = "eve@south.example", Fay = "fay@south.example";
    public static readonly DateTimeOffset Start = new(2026, 6, 1, 8, 0, 0, TimeSpan.Zero);
    readonly string directory;
    readonly Dictionary<string, IMailProvider> clients = [];
    int number;

    ControlledLab(string directory, LabClock clock)
    {
        this.directory = directory;
        Clock = clock;
        Service = ControlledService.Open(directory, clock);
    }

    public LabClock Clock { get; }
    public ControlledService Service { get; private set; }
    public FaultPlan Faults => Service.Faults;

    public static async Task<ControlledLab> OpenAsync(Suite suite, string name)
    {
        var lab = new ControlledLab(suite.Folder("controlled-" + name), new(Start));
        await lab.Service.WriteAsync(w =>
        {
            foreach (var (person, address, aliases) in ((string, string, string[])[])[("Ann North", Ann, ["ann.n@north.example"]), ("Bob North", Bob, []), ("Cat North", Cat, []), ("Front Desk", Desk, []), ("Eve South", Eve, []), ("Fay South", Fay, [])])
                Mailboxes.Create(w, new(new(person, address), Company: address.Contains("north") ? "North" : "South"), person, address == Desk, aliases);
            Mailboxes.Grant(w, Desk, Ann, onBehalf: false);
            Mailboxes.Grant(w, Desk, Bob, onBehalf: true);
            Mailboxes.Group(w, new("Inner", "inner@north.example"), new("Cat North", Cat), new("Everyone", "all@north.example"));
            Mailboxes.Group(w, new("Everyone", "all@north.example"), new("Ann North", "ann.n@north.example"), new("Bob North", Bob), new("Inner", "inner@north.example"));
            return 0;
        }, null, default);
        return lab;
    }

    /// <summary>Closes the service and opens the same folder again, as a restart would.</summary>
    public void Restart()
    {
        clients.Clear();
        Service.Dispose();
        Service = ControlledService.Open(directory, Clock);
    }

    public IMailProvider As(string account) => clients.TryGetValue(account, out var client) ? client : clients[account] = Service.Connect(account);
    public ICalendar Calendar(string account) => (ICalendar)As(account);
    public Task Pass(TimeSpan time) { Clock.Advance(time); return Service.AdvanceAsync(); }

    public Submission Mail(string from, string to, string subject = "Subject", string body = "Hello", string cc = "", string bcc = "", string? account = null, Action<MimeMessage>? shape = null, DateTimeOffset? defer = null, string? shared = null, string? token = null)
    {
        static MailAddress[] People(string list) => [.. list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(a => new MailAddress(a[..a.IndexOf('@')], a))];
        using var message = new MimeMessage { Subject = subject, Date = Clock.GetUtcNow(), MessageId = $"lab.{++number}@{from[(from.IndexOf('@') + 1)..]}", Body = new TextPart("plain") { Text = body } };
        message.From.Add(new MailboxAddress("Sender", from));
        foreach (var a in People(to)) message.To.Add(new MailboxAddress(a.Name, a.Address));
        foreach (var a in People(cc)) message.Cc.Add(new MailboxAddress(a.Name, a.Address));
        shape?.Invoke(message);
        using var stream = new MemoryStream();
        message.WriteTo(stream);
        return new(account ?? from, token ?? "token-" + number, new("Sender", from), People(to), People(cc), People(bcc), stream.ToArray(), message.MessageId, defer, shared);
    }

    public Task<SubmitResult> Send(Submission s) => As(s.Account).SubmitAsync(s, default);
    public async Task<MessageKey> Sent(Submission s) => await Send(s) is { Outcome: SubmitOutcome.Accepted, SentItem: { } key } ? key : throw new InvalidOperationException("The lab message was refused.");

    public IReadOnlyList<StoredItem> In(string account, FolderKind kind = FolderKind.Inbox) => [.. Service.Inspect(account).Where(i => i.Folder.Kind == kind)];
    public int Stored() => Service.AccountIds.Sum(a => Service.Inspect(a).Count);

    public async Task<List<MessageHeader>> Headers(string account)
    {
        List<MessageHeader> all = [];
        await foreach (var page in As(account).SyncAsync(account, null, default)) all.AddRange(page.Upserts);
        return all;
    }
    public async Task<MessageHeader> Header(StoredItem item) => (await Headers(item.Key.Account)).Single(h => h.Key == item.Key);
    public async Task<string> Folder(string account, FolderKind kind) => (await As(account).FoldersAsync(account, default)).First(f => f.Kind == kind).Id;

    public static MimeMessage Open(StoredItem item) => MimeMessage.Load(new MemoryStream(item.Mime));
    public static string Raw(StoredItem item) => Encoding.UTF8.GetString(item.Mime);
    public static async Task<MailError?> Error(Func<Task> action)
    {
        try { await action(); return null; }
        catch (MailException ex) { return ex.Error; }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in clients.Values) await client.DisposeAsync();
        Service.Dispose();
    }
}
