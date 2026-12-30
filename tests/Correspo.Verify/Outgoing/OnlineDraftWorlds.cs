using System.Reflection;
using System.Text.RegularExpressions;
using Correspo.Controlled;
using Correspo.Formats;
using Correspo.Outgoing;
using Correspo.Verify.ImapFakes;
using Correspo.Verify.OutgoingFakes;
using MimeKit;

namespace Correspo.Verify.DraftFakes;

/// <summary>A draft as another device shows it.</summary>
/// <param name="Waiting">It was sent for later and waits among the drafts, so nobody can send it once more.</param>
sealed record Seen(string Id, string Subject, string Text, string Bcc, string Files, bool Unread, bool Waiting = false);

/// <summary>One mailbox on a stand-in, and another device that uses it too. Nothing here can reach a real mailbox.</summary>
abstract class Far : IAsyncDisposable
{
    public abstract Account Account { get; }
    public abstract IMailProvider Provider { get; }
    public abstract TimeProvider Clock { get; }
    /// <summary>Somebody this mailbox can write to.</summary>
    public abstract MailAddress Friend { get; }
    public abstract Seen[] Drafts();
    public abstract int In(FolderKind kind);
    /// <summary>What lies in one of the folders Drafts, Sent and Deleted.</summary>
    public abstract Seen[] Lying(FolderKind kind);
    readonly HashSet<string> everSent = [];
    public Seen[] Sent() { var now = Lying(FolderKind.Sent); lock (everSent) everSent.UnionWith(now.Select(x => x.Id)); return now; }
    /// <summary>What was seen in Sent Items and isn't there any more.</summary>
    public string[] Lost() { var now = Lying(FolderKind.Sent).Select(x => x.Id).ToHashSet(); lock (everSent) return [.. everSent.Where(id => !now.Contains(id))]; }
    /// <summary>The other device sends a draft that lies in the mailbox. Its words are what lies there at that moment.</summary>
    public abstract Task SendAsync(string subject);
    /// <summary>Time goes by, and the service does what it does in it.</summary>
    public virtual Task PassAsync(TimeSpan time) => Task.CompletedTask;
    /// <summary>How soon a check can wait for something that was sent for later.</summary>
    public virtual TimeSpan Later => TimeSpan.FromSeconds(3);
    /// <summary>Begins a draft on the other device.</summary>
    public abstract Task BeginAsync(MimeMessage draft);
    public abstract Task EditAsync(string subject, string next, string words);
    /// <summary>Writes the body as it is given.</summary>
    public virtual Task WriteAsync(string subject, string html) => throw new NotSupportedException();
    /// <summary>Deleted Items on the other device, or gone for good.</summary>
    public abstract Task DropAsync(string subject, bool forGood);
    /// <param name="seconds">How long it may really take on a PC that has nothing else to do.</param>
    public virtual async Task UntilAsync(Func<bool> done, string what, double seconds = 12)
    {
        for (long end = Environment.TickCount64 + (long)(seconds * 1000 * Suite.Patience); !done();) { if (Environment.TickCount64 > end) throw new TimeoutException("It never came to this: " + what); await Task.Delay(4); }
    }
    public virtual Task RunAsync(Task work) => work;
    public abstract ValueTask DisposeAsync();

    protected static Seen Look(string id, byte[] mime, bool unread, IEnumerable<string>? bcc = null)
    {
        var m = MimeMessage.Load(new MemoryStream(mime));
        string text = m.HtmlBody is { } html ? System.Net.WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, "<(head|style)[\\s\\S]*?</\\1>", "", RegexOptions.IgnoreCase), "<[^>]*>", " ")) : m.TextBody ?? "";
        return new(id, m.Subject ?? "", Regex.Replace(text, @"\s+", " ").Trim(), string.Join(',', bcc ?? m.Bcc.Mailboxes.Select(b => b.Address)), string.Join(',', m.Attachments.OfType<MimePart>().Select(a => a.FileName).Order()), unread);
    }
}

sealed class PracticeFar : Far
{
    readonly ControlledLab lab; readonly IMailProvider other;
    PracticeFar(ControlledLab lab) => (this.lab, other) = (lab, lab.Service.Connect(ControlledLab.Ann));
    public static async Task<Far> OpenAsync(Suite s) { var far = new PracticeFar(await ControlledLab.OpenAsync(s, "drafts")); far.account = (await far.Provider.AccountsAsync(default)).Single(); return far; }
    Account account = null!;
    public override Account Account => account;
    public override IMailProvider Provider => lab.As(ControlledLab.Ann);
    public override TimeProvider Clock => lab.Clock;
    public override MailAddress Friend => new("Bob North", ControlledLab.Bob);
    IReadOnlyList<StoredItem> There => lab.In(ControlledLab.Ann, FolderKind.Drafts);
    StoredItem One(string subject) => There.Single(i => ControlledLab.Open(i).Subject == subject);
    public override Seen[] Drafts() => [.. There.Select(i => Look(i.Key.Id, i.Mime, i.Unread))];
    public override int In(FolderKind kind) => lab.In(ControlledLab.Ann, kind).Count;
    public override Seen[] Lying(FolderKind kind) => [.. lab.In(ControlledLab.Ann, kind).Select(i => Look(i.Key.Id, i.Mime, i.Unread))];
    public override async Task SendAsync(string subject)
    {
        var one = One(subject); var m = ControlledLab.Open(one); static MailAddress[] People(InternetAddressList list) => [.. list.Mailboxes.Select(p => new MailAddress(p.Name ?? "", p.Address))]; var (to, cc, bcc) = (People(m.To), People(m.Cc), People(m.Bcc)); m.Bcc.Clear();
        var said = await other.SubmitAsync(new(ControlledLab.Ann, Guid.NewGuid().ToString("N"), new("Ann North", ControlledLab.Ann), to, cc, bcc, GraphMail.World.Bytes(m), m.MessageId ?? ""), default); if (said.Outcome != SubmitOutcome.Accepted) throw new InvalidOperationException("The phone couldn't send: " + said.Message);
        await other.ApplyAsync(new MailChange.Purge([one.Key]), default); Sent();
    }
    public override Task PassAsync(TimeSpan time) => lab.Pass(time);
    Submission Pack(MimeMessage m) => new(ControlledLab.Ann, Guid.NewGuid().ToString("N"), new("Ann North", ControlledLab.Ann), [], [], [.. m.Bcc.Mailboxes.Select(b => new MailAddress(b.Name ?? "", b.Address))], GraphMail.World.Bytes(m), "");
    public override Task BeginAsync(MimeMessage draft) => ((IDraftFolder)other).PutDraftAsync(Pack(draft), null, default);
    public override Task EditAsync(string subject, string next, string words)
    {
        var one = One(subject); var m = ControlledLab.Open(one); m.Subject = next; Texts.Reword(m, words); return ((IDraftFolder)other).PutDraftAsync(Pack(m), one.Key.Id, default);
    }
    public override Task WriteAsync(string subject, string html) { var one = One(subject); var m = ControlledLab.Open(one); m.Body = new TextPart("html") { Text = $"<html><body>{html}</body></html>" }; return ((IDraftFolder)other).PutDraftAsync(Pack(m), one.Key.Id, default); }
    public override async Task DropAsync(string subject, bool forGood)
    {
        var key = One(subject).Key; string bin = (await other.FoldersAsync(ControlledLab.Ann, default)).First(f => f.Kind == FolderKind.Deleted).Id;
        await other.ApplyAsync(forGood ? new MailChange.Purge([key]) : new MailChange.Move([key], bin), default);
    }
    public override async ValueTask DisposeAsync() { await other.DisposeAsync(); await lab.DisposeAsync(); }
}

/// <param name="restless">The service touches every draft again by itself, soon after it was saved and once more later.</param>
/// <param name="slow">How long each answer takes.</param>
/// <param name="anew">What the phone sends is a new item. The draft itself goes for good.</param>
sealed class GraphFar(TimeSpan? late = null, bool restless = false, TimeSpan? slow = null, bool anew = false) : Far
{
    readonly GraphMail.World world = Made(late, restless, slow);
    static GraphMail.World Made(TimeSpan? late, bool restless, TimeSpan? slow)
    {
        var w = new GraphMail.World(TimeSpan.FromSeconds(20)); w.Graph.DraftDelay = late ?? TimeSpan.Zero; if (restless) w.Graph.Restless = [TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(40)];
        if (slow is { } wait) w.Graph.Slowness = a => a.Path.Contains("delta") ? TimeSpan.Zero : wait; return w;
    }
    public GraphMail.FakeGraph Graph => world.Graph;
    public override Account Account => GraphMail.World.Owner;
    public override IMailProvider Provider => world.Provider;
    public override TimeProvider Clock => world.Clock;
    public override MailAddress Friend => GraphMail.World.Layla;
    GraphMail.Item One(string subject) => world.Graph.In("drafts").Single(i => i.Subject == subject && i.Due == null);
    public override Seen[] Drafts() => At("drafts");
    Seen[] At(string folder) => [.. world.Graph.In(folder).Select(i => Look(i.Lasting, i.Mime, !i.Read, i.Fields["bccRecipients"]!.AsArray().Select(p => (string)p!["emailAddress"]!["address"]!)) with { Files = string.Join(',', i.Files.Where(f => !(bool)f["isInline"]!).Select(f => (string)f["name"]!).Order()), Waiting = i.Due != null })];
    public override Seen[] Lying(FolderKind kind) => At(kind switch { FolderKind.Deleted => "deleteditems", FolderKind.Sent => "sentitems", _ => "drafts" });
    public override Task SendAsync(string subject) { world.Graph.Dispatch(One(subject), anew); Sent(); return Task.CompletedTask; }
    public override Task PassAsync(TimeSpan time) => world.Run(Task.Delay(time, world.Clock));
    public override TimeSpan Later => TimeSpan.FromHours(3);
    public override int In(FolderKind kind) => world.Graph.In(kind == FolderKind.Deleted ? "deleteditems" : "sentitems").Length;
    public override Task BeginAsync(MimeMessage draft)
    {
        var bcc = draft.Bcc.Mailboxes.ToArray(); world.Graph.Put(GraphMail.World.Bytes(draft), "drafts", world.Clock.GetUtcNow(), true, i => i.Fields["bccRecipients"] = new System.Text.Json.Nodes.JsonArray([.. bcc.Select(b => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["emailAddress"] = new System.Text.Json.Nodes.JsonObject { ["name"] = b.Name ?? "", ["address"] = b.Address } })]));
        return Task.CompletedTask;
    }
    public override Task EditAsync(string subject, string next, string words) { world.Graph.Rewrite(One(subject), next, $"<html><body><p>{words}</p></body></html>"); return Task.CompletedTask; }
    public override Task DropAsync(string subject, bool forGood) { var i = One(subject); if (forGood) world.Graph.Destroy(i); else world.Graph.Shift(i, "deleteditems"); return Task.CompletedTask; }
    public override Task UntilAsync(Func<bool> done, string what, double seconds = 12) => world.Until(done, what, 60 * 24);
    public override Task RunAsync(Task work) => world.Run(work);
    public override ValueTask DisposeAsync() => world.DisposeAsync();
}

/// <param name="anew">The phone gives what it sends a message id of its own, as some do.</param>
sealed class ImapFar(Suite s, string name, Traits traits, bool anew = false) : Far
{
    readonly ImapWorld world = new(s, "drafts-" + name, traits);
    StandInStore Mail => world.Server.Mail;
    public StandIn Server => world.Server;
    public override Account Account => ImapWorld.Mira;
    public override IMailProvider Provider => world.Provider;
    public override TimeProvider Clock => TimeProvider.System;
    public override MailAddress Friend => new("Lena Ortiz", "lena@cove.example");
    Box Shelf => Mail.Used("\\Drafts");
    ImapFakes.Letter One(string subject) { lock (Mail.Gate) return Shelf.Slots.Select(x => x.Letter).Single(l => l.Mime.Subject == subject); }
    public override Seen[] Drafts() { lock (Mail.Gate) return [.. Shelf.Slots.Select(x => Look(x.Uid.ToString(), x.Letter.Bytes, !x.Letter.Flags.Contains("\\Seen")))]; }
    public override int In(FolderKind kind) { lock (Mail.Gate) return Mail.Used(kind == FolderKind.Deleted ? "\\Trash" : "\\Sent").Slots.Count; }
    public override Seen[] Lying(FolderKind kind) { lock (Mail.Gate) return [.. Mail.Used(kind switch { FolderKind.Deleted => "\\Trash", FolderKind.Sent => "\\Sent", _ => "\\Drafts" }).Slots.Select(x => Look(x.Uid.ToString(), x.Letter.Bytes, !x.Letter.Flags.Contains("\\Seen")))]; }
    /// <summary>The draft disappears, and a copy of what went out appears in Sent.</summary>
    public override Task SendAsync(string subject)
    {
        var old = One(subject); var m = MimeMessage.Load(new MemoryStream(old.Bytes)); if (anew) m.MessageId = Guid.NewGuid().ToString("N") + "@phone.example";
        Mail.Remove(old); Mail.Deliver(Mail.Used("\\Sent").Name, GraphMail.World.Bytes(m), DateTimeOffset.UtcNow, "\\Seen", "\\Sent"); Sent(); return Task.CompletedTask;
    }
    void Store(MimeMessage m) => Mail.Deliver(Shelf.Name, GraphMail.World.Bytes(m), DateTimeOffset.UtcNow, "\\Draft \\Seen", "\\Draft");
    public override Task BeginAsync(MimeMessage draft) { Store(draft); return Task.CompletedTask; }
    /// <summary>A message on such a server never changes. Another program stores the new version and takes the old one away, under the same message id.</summary>
    public override Task EditAsync(string subject, string next, string words)
    {
        var old = One(subject); var m = MimeMessage.Load(new MemoryStream(old.Bytes)); m.Subject = next; Texts.Reword(m, words); Store(m); Mail.Remove(old); return Task.CompletedTask;
    }
    public override Task DropAsync(string subject, bool forGood) { var old = One(subject); if (forGood) Mail.Remove(old); else Mail.Move(old, Shelf, Mail.Used("\\Trash")); return Task.CompletedTask; }
    public override ValueTask DisposeAsync() => world.DisposeAsync();
}

static class Texts
{
    public static void Reword(MimeMessage m, string words)
    {
        foreach (var part in m.BodyParts.OfType<TextPart>().Where(p => !p.IsAttachment)) part.Text = part.IsHtml ? $"<html><body><p>{words}</p></body></html>" : words;
    }
}

/// <summary>A mail service whose line can break before or after it did what it was asked.</summary>
interface IDraftMail : IMailProvider, IDraftFolder;
class Line : DispatchProxy
{
    object target = null!;
    /// <summary>Gets the name of what is asked, and may throw.</summary>
    public Action<string> Before = _ => { }, After = _ => { };
    public Connection? State;
    public readonly List<string> Asked = [];
    public static (IDraftMail Mail, Line Line) To(IMailProvider target) { var mail = Create<IDraftMail, Line>(); var line = (Line)(object)mail; line.target = target; return (mail, line); }
    public string Last() { lock (Asked) return string.Join(' ', Asked.TakeLast(8)); }
    public int Count(string name) { lock (Asked) return Asked.Count(a => a == name); }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        string name = method!.Name; if (name == "ServiceOf") return this; if (name == "ConnectionOf" && State is { } state) return state;
        if (name == "DisposeAsync") return ValueTask.CompletedTask;
        lock (Asked) Asked.Add(name);
        if (name is not ("DraftAsync" or "PutDraftAsync" or "ApplyAsync")) return method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, args, null);
        return typeof(Line).GetMethod(nameof(PassAsync), BindingFlags.Instance | BindingFlags.NonPublic)!.MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(this, [name, (Func<object>)(() => method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, args, null)!)]);
    }
    async Task<T> PassAsync<T>(string name, Func<object> ask) { Before(name); var said = await ((Task<T>)ask()).ConfigureAwait(false); After(name); return said; }
}

/// <summary>This PC: the real index, draft store, planner, formats and Outbox, put together as the app does it.</summary>
sealed class Near(Far far, string folder) : IAsyncDisposable
{
    public readonly ManualClock Clock = new(new(2026, 3, 18, 8, 30, 0, TimeSpan.Zero));
    public readonly MessageFormats Formats = new();
    public Mailbox Box = null!; public DraftStore Drafts = null!; public OnlineDrafts Online = null!; public Outbox Outbox = null!; public Line Line = null!; public ReplyPlanner Planner = null!;
    public readonly List<DraftNews> News = [];
    public readonly HashSet<Guid> Open = [];
    public bool Wanted = true;
    public string Account => far.Account.Id;

    public async Task<Near> StartAsync()
    {
        (var mail, Line) = Line.To(far.Provider);
        Drafts = new(Path.Combine(folder, "drafts"), Clock); Box = new(mail, Formats, Drafts, Path.Combine(folder, "index"), far.Clock); Planner = new(Box, Drafts, Formats, Clock);
        Outbox = new(mail, Drafts, Formats, Path.Combine(folder, "outbox"), far.Clock);
        Online = new(Box, Drafts, Planner, Formats, Clock) { Wanted = () => Wanted, Open = id => { lock (Open) return Open.Contains(id); } };
        Online.News += n => { lock (News) News.Add(n); }; Outbox.Objection = Online.ObjectionAsync;
        await far.RunAsync(Box.StartAsync(default)); await far.RunAsync(Outbox.StartAsync(default));
        await far.UntilAsync(() => Box.Status is { IndexComplete: true, Busy: false }, "the index"); Online.Start(TimeSpan.FromSeconds(5));
        return this;
    }
    public async Task StopAsync() { await far.RunAsync(Online.DisposeAsync().AsTask()); Outbox.Dispose(); await far.RunAsync(Box.DisposeAsync().AsTask()); Drafts.Dispose(); }
    /// <summary>
    /// Lets a second go by over and over until it is so. What is waited for happens by this clock, so it is this clock that says when it has taken too long: on a PC without free memory every turn takes many times as
    /// long, and the minute after which a draft is tried again didn't fit into a few real seconds any more. The real time is only there to end a check that hangs.
    /// </summary>
    public Task UntilAsync(Func<bool> done, string what)
    {
        int turn = 0; var began = Clock.GetUtcNow();
        return far.UntilAsync(() =>
        {
            if (done()) return true; if (++turn % 3 != 0) return false;
            Clock.Advance(TimeSpan.FromSeconds(1)); return Clock.GetUtcNow() - began < TimeSpan.FromMinutes(10) ? false : throw new TimeoutException("It never came to this in ten minutes: " + what);
        }, what, 60);
    }
    /// <summary>Everything there is to do has been done, and what the mailbox had to say has been heard.</summary>
    public async Task RestAsync()
    {
        for (int i = 0; i < 2; i++)
        {
            await far.RunAsync(Box.SyncAsync(default)); Clock.Advance(TimeSpan.FromSeconds(12));
            // A timer that is set in the very moment this clock is moved comes late, and a clock that is moved by hand doesn't go on by itself as a real one does.
            int turn = 0; await far.UntilAsync(() => { if (!Online.Busy && !Box.Status.Busy) return true; if (++turn % 300 == 0) Clock.Advance(TimeSpan.FromSeconds(1)); return false; }, "rest");
        }
    }
    public async Task<Draft> WriteAsync(string subject, string words, Func<Draft, Draft>? with = null)
    {
        var draft = new Draft { Id = Guid.NewGuid(), Account = Account, From = far.Account.Address, Subject = subject, Html = $"<div>{words}</div>", To = [far.Friend] };
        return await Drafts.SaveAsync(with?.Invoke(draft) ?? draft, default);
    }
    public async Task<Draft> ChangeAsync(Guid id, Func<Draft, Draft> change) => await Drafts.SaveAsync(change((await Drafts.GetAsync(id, default))!), default);
    /// <summary>The mailbox has it, and nothing about that is open any more.</summary>
    public bool Settled(Guid id) => Drafts.CopyAsync(id, default).GetAwaiter().GetResult() is { Id: not null, Next: null, Old: null } && !Online.Busy;
    public string Asked() => Line.Last() + " · " + Online.Trouble;
    public Draft? Draft(Guid id) => Drafts.GetAsync(id, default).GetAwaiter().GetResult();
    /// <summary>What the Drafts list shows, a star before each one that isn't on this PC.</summary>
    public string Listed() => string.Join(" | ", Box.ListAsync(new ListScope(ScopeKind.Drafts, Account), BoxFilter.All, default).GetAwaiter().GetResult().Rows.Select(r => (r.Key.IsLocalDraft ? "" : "*") + r.Header.Subject).Order(StringComparer.Ordinal));
    public MessageHeader? Foreign(string subject) => Box.ListAsync(new ListScope(ScopeKind.Drafts, Account), BoxFilter.All, default).GetAwaiter().GetResult().Rows.Select(r => r.Header).FirstOrDefault(h => !h.Key.IsLocalDraft && h.Subject == subject);
    public string Words(Guid id) => Draft(id) is { } d ? Regex.Replace(Formats.PlainText(d.Html), @"\s+", " ").Trim() : "gone";
    public async ValueTask DisposeAsync() => await StopAsync();
}
