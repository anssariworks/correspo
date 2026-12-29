namespace Correspo.Shell;

/// <summary>
/// Tells news from mail that only turned up again. News is what came after the newest email Correspo already had, be that a minute ago or before
/// the PC slept through the night. The clock of the mail service alone is asked, so a wrong clock on this PC hides nothing.
/// </summary>
/// <param name="looked">When the mailbox was last looked at before this session.</param>
sealed class Arrivals(DateTimeOffset looked)
{
    /// <summary>An email can take a moment from one server to the next, and then arrives behind a newer one.</summary>
    static readonly TimeSpan Late = TimeSpan.FromMinutes(5);
    readonly Dictionary<string, DateTimeOffset> newest = []; IReadOnlyDictionary<string, DateTimeOffset> line = new Dictionary<string, DateTimeOffset>();
    /// <summary>What was seen arriving already. Moved to another folder it has a new key, and is still no news.</summary>
    readonly HashSet<string> seen = [];

    /// <summary>The line between old and new, as it stood when this round of fetching began. Pages of one round may come newest first.</summary>
    public IReadOnlyDictionary<string, DateTimeOffset> Line => line;
    /// <summary>A round of fetching is over. What it brought is known from now on.</summary>
    public void Settle() => line = new Dictionary<string, DateTimeOffset>(newest);
    /// <summary>A mailbox is fetched for the first time: everything up to now is old.</summary>
    public void Begin(IEnumerable<string> accounts, DateTimeOffset now) { foreach (var a in accounts.Distinct()) newest[a] = now; Settle(); }
    public bool Fresh(MessageHeader h, IReadOnlyDictionary<string, DateTimeOffset> line, DateTimeOffset now)
    {
        bool first = h.InternetMessageId.Length == 0 || seen.Add(h.InternetMessageId); if (seen.Count > 4000) seen.Clear();
        string of = h.Key.Account; bool fresh = first && h.Received > line.GetValueOrDefault(of, looked) - Late;
        // A date in the future would make everything after it old.
        var at = h.Received < now ? h.Received : now; if (at > newest.GetValueOrDefault(of, looked)) newest[of] = at; return fresh;
    }
}
