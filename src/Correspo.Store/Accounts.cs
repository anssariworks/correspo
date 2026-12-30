namespace Correspo;

/// <summary>
/// The accounts in the order in which their copies of one email count: the user's own first, then archives and shared mailboxes.
/// The first copy stands for the others in lists that don't show folders.
/// </summary>
internal sealed class Accounts(IReadOnlyList<(long Id, bool Shared)> order)
{
    /// <param name="account">Only this account and the shared mailboxes reached through it. A copy anywhere else then has no say.</param>
    public static Accounts Of(Db db, string? account = null)
    {
        var all = db.All("SELECT id, json FROM account ORDER BY position", r => (Id: r.GetInt64(0), Account: Headers.Parse<Account>(r.GetString(1))));
        var around = account == null ? null : Account.Around([.. all.Select(a => a.Account)], account).Select(a => a.Id).ToHashSet();
        var some = around == null ? all : [.. all.Where(a => around.Contains(a.Account.Id))];
        return new([.. some.Select(a => (a.Id, Shared: !a.Account.Own)).OrderBy(a => a.Shared)]) { Names = around };
    }
    /// <summary>The names of the accounts these are limited to, or null for all of them.</summary>
    public IReadOnlySet<string>? Names { get; private init; }
    /// <summary>SQL that is true for a message in one of them.</summary>
    public string Holds => Names == null ? "1" : $"m.account IN ({string.Join(',', order.Select(a => a.Id))})";

    readonly Dictionary<long, long> places = order.Select((a, i) => (a.Id, Place: (a.Shared ? 1L << 40 : 0) + i)).ToDictionary(a => a.Id, a => a.Place);

    /// <summary>The lowest value wins: own before shared, received before sent, first account before the next.</summary>
    public long Standing(long account, long outgoing) => places.GetValueOrDefault(account) + (outgoing << 20);

    /// <summary>SQL that is true for message m when an earlier account received the same email and that copy, o, meets the condition.</summary>
    public string Stood(string condition) => order.Count < 2 ? "0" : "(" + string.Join(" OR ", order.Skip(1).Select((a, i) =>
        $"m.account={a.Id} AND EXISTS(SELECT 1 FROM message o WHERE o.mid=m.mid AND o.account IN ({string.Join(',', order.Take(i + 1).Select(e => e.Id))}) AND o.outgoing=0 AND o.draft=0 AND o.gone=0 AND o.zone=0 AND {condition})")) + ")";

    /// <summary>
    /// SQL for a column of message m as the copy that stands for it holds it. A search for unread or flagged mail asks this, so that a copy
    /// in a shared mailbox never answers for an email the user has in a mailbox of their own, and both copies give the same answer.
    /// </summary>
    public string Spoken(string column) => order.Count < 2 ? "m." + column : "(CASE m.account " + string.Join(' ', order.Skip(1).Select((a, i) =>
        $"WHEN {a.Id} THEN coalesce((SELECT o.{column} FROM message o WHERE o.mid=m.mid AND o.account IN ({string.Join(',', order.Take(i + 1).Select(e => e.Id))}) AND o.outgoing=0 AND o.draft=0 AND o.gone=0 AND o.zone=0 ORDER BY CASE o.account {string.Join(' ', order.Take(i + 1).Select((e, n) => $"WHEN {e.Id} THEN {n}"))} END, o.id LIMIT 1), m.{column})")) + $" ELSE m.{column} END)";
}