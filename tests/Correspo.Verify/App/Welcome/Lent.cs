using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Correspo.Controlled;

namespace Correspo.Verify;

/// <summary>
/// A practice mailbox under the id and the address of an account somebody added, so the window meets what a real one would give it. Everything that names the account is translated on its way in and out.
/// What it is given to send goes nowhere and is written down in <see cref="Sent"/>.
/// </summary>
class Lent : DispatchProxy
{
    interface IAll : IMailProvider, IDirectory, ICalendar, IAutomaticReplies, IMailRules;
    /// <summary>A mailbox that offers mail and nothing else, as many do.</summary>
    interface IPlain : IMailProvider;
    object inner = null!; Account box = null!; string own = "", root = ""; bool plain;
    static readonly Dictionary<string, ControlledService> services = []; static readonly Dictionary<string, Connection> now = []; static event Action<string>? Told;
    /// <summary>Mail accepted for sending, with the address it was handed to.</summary>
    public static List<(string Box, Submission What)> Sent { get; } = [];
    /// <summary>How often each address was asked for its mail from the beginning.</summary>
    public static Dictionary<string, int> Whole { get; } = [];
    /// <summary>What the service says about its connection in place of the truth.</summary>
    public static void Say(Connection? value, string? address = null)
    {
        foreach (string a in address != null ? [address] : services.Keys.Select(k => k[(k.IndexOf('|') + 1)..]).ToArray()) { if (value is { } v) now[a] = v; else now.Remove(a); Told?.Invoke(a); }
    }
    static Connection State(string address) => now.GetValueOrDefault(address, Connection.Online);
    public static ControlledService ServiceOf(string root, string address) => services[root + "|" + address];
    /// <param name="own">The practice account that stands behind it.</param>
    public static IMailProvider For(Account box, TimeProvider clock, string root, string? own = null, bool plain = false)
    {
        string key = root + "|" + box.Address.Address;
        if (!services.TryGetValue(key, out var service)) services[key] = service = Task.Run(() => PracticeWorld.CreateAsync(Path.Combine(root, box.Id), clock)).GetAwaiter().GetResult();
        IMailProvider p = plain ? Create<IPlain, Lent>() : Create<IAll, Lent>(); var l = (Lent)(object)p; (l.own, l.box, l.root, l.plain) = (own ?? Mail.Sam, box, root, plain); l.inner = service.Connect(l.own); return p;
    }
    Action<Connection>? heard; Action<string>? hears;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        string me = box.Address.Address;
        switch (method!.Name)
        {
            case "add_ConnectionChanged": heard += (Action<Connection>)args![0]!; if (hears == null) Told += hears = a => { if (a == me) heard?.Invoke(State(me)); }; return null;
            case "remove_ConnectionChanged": heard -= (Action<Connection>)args![0]!; return null;
            case "add_Changed": { var tell = (Action<string>)args![0]!; ((IMailProvider)inner).Changed += _ => tell(box.Id); return null; }
            case "remove_Changed": return null;
            case "get_Connection" or nameof(IMailProvider.ConnectionOf): return State(me);
            case "get_Info" or nameof(IMailProvider.InfoOf): return plain ? new ProviderInfo("plain", "Plain mail", true, Capability.All & ~(Capability.Calendar | Capability.Rules | Capability.AutomaticReplies | Capability.SendLater | Capability.Recall)) : ((IMailProvider)inner).Info;
            case nameof(IMailProvider.ServiceOf): return this;
            case nameof(IMailProvider.AccountsAsync): return Task.FromResult<IReadOnlyList<Account>>([box]);
            case nameof(IMailProvider.SubmitAsync): Reach(); lock (Sent) Sent.Add((me, (Submission)args![0]!)); return Task.FromResult(new SubmitResult(SubmitOutcome.Accepted));
            case nameof(IMailProvider.SubmissionAsync): return Task.FromResult(SubmissionState.NotFound);
            case nameof(IMailProvider.SyncAsync): Reach(); if (args![1] == null) lock (Whole) Whole[me] = Whole.GetValueOrDefault(me) + 1; return Pages(((IMailProvider)inner).SyncAsync(own, (string?)args[1], (CancellationToken)args[2]!));
        }
        if (typeof(Task).IsAssignableFrom(method.ReturnType)) Reach();
        var named = method.GetParameters(); var given = args?.Select((a, i) => a is string s ? named[i].Name == "account" && s == box.Id ? own : s : Map(a, box.Id, own)).ToArray();
        object? result; try { result = method.Invoke(inner, given); } catch (TargetInvocationException ex) { throw ex.InnerException!; }
        if (result is not Task task || !method.ReturnType.IsGenericType) return result;
        return GetType().BaseType!.GetMethod(nameof(Back), BindingFlags.NonPublic | BindingFlags.Instance)!.MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(this, [task]);
    }
    void Reach() { if (State(box.Address.Address) is not Connection.Online and var c) throw new MailException(c == Connection.SignInRequired ? MailError.SignInRequired : MailError.Offline, "This service can't be reached."); }
    async Task<T> Back<T>(Task<T> task) => (T)Map(await task.ConfigureAwait(false), own, box.Id)!;
    async IAsyncEnumerable<SyncPage> Pages(IAsyncEnumerable<SyncPage> pages, [EnumeratorCancellation] CancellationToken cancel = default) { await foreach (var p in pages.WithCancellation(cancel).ConfigureAwait(false)) yield return (SyncPage)Map(p, own, box.Id)!; }

    /// <summary>The same value with one account's id in place of another's, wherever something says which account it belongs to.</summary>
    static object? Map(object? value, string from, string to)
    {
        if (value is null or string or byte[] or MailAddress || value.GetType() is not { } type || type.IsPrimitive || type.IsEnum) return value;
        if (value is IEnumerable all && type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)) is { } list)
        {
            var kind = list.GetGenericArguments()[0]; if (!Ours(kind)) return value;
            var items = all.Cast<object?>().Select(i => Map(i, from, to)).ToArray(); var next = Array.CreateInstance(kind, items.Length); items.CopyTo(next, 0); return next;
        }
        if (!Ours(type)) return value;
        object made = type.IsValueType ? RuntimeHelpers.GetObjectValue(value) : type.GetMethod("<Clone>$")?.Invoke(value, null) ?? value; if (ReferenceEquals(made, value) && !type.IsValueType) return value;
        foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.GetIndexParameters().Length == 0))
        {
            var old = p.GetValue(value); var changed = p.Name == "Account" && old as string == from ? to : Map(old, from, to);
            if (!ReferenceEquals(old, changed)) p.SetValue(made, changed);
        }
        return made;
    }
    static bool Ours(System.Type type) => type.Namespace?.StartsWith("Correspo", StringComparison.Ordinal) == true && !type.IsEnum && type != typeof(MailAddress);
}
