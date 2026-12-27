using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Correspo.Graph;

/// <summary>Message ids, kept packed until somebody looks inside. The ids of one mailbox differ only at their end, so each costs a few characters.</summary>
internal sealed class IdSet
{
    string? packed;
    HashSet<string>? ids;

    public IdSet(string packed = "") => this.packed = packed;

    HashSet<string> Open()
    {
        if (ids != null) return ids;
        ids = new(StringComparer.Ordinal);
        if (packed!.Length == 0) return ids;
        var parts = packed.Split(' ');
        foreach (var end in parts.AsSpan(2)) ids.Add(parts[1] + end);
        return ids;
    }

    public int Count => ids?.Count ?? (packed!.Length == 0 ? 0 : int.Parse(packed.AsSpan(0, packed.IndexOf(' ')), CultureInfo.InvariantCulture));
    public IReadOnlyCollection<string> All => Open();
    public bool Contains(string id) => Count > 0 && Open().Contains(id);
    public void Add(string id) { if (Open().Add(id)) packed = null; }
    public bool Remove(string id) { if (Count == 0 || !Open().Remove(id)) return false; packed = null; return true; }

    /// <summary>The number of ids, what all of them begin with, and how each goes on.</summary>
    public string Pack()
    {
        if (packed != null) return packed;
        if (ids!.Count == 0) return packed = "";
        var first = ids.First();
        // One character less than the shortest, so that no end is empty.
        int same = ids.Min(i => i.Length) - 1;
        foreach (var id in ids) same = Math.Min(same, id.AsSpan().CommonPrefixLength(first));
        var text = new StringBuilder(ids.Count * (first.Length - same + 1) + same + 12).Append(CultureInfo.InvariantCulture, $"{ids.Count} ").Append(first, 0, same);
        foreach (var id in ids) text.Append(' ').Append(id, same, id.Length - same);
        return packed = text.ToString();
    }

    public static bool Fits(string id) => id.Length > 0 && !id.Any(c => c is <= ' ' or > '~');
}

/// <summary>How far one folder has been read.</summary>
internal sealed class Reading
{
    /// <summary>Where to go on: the next page, or once <see cref="Done"/> the question what has changed since. Null means from the start.</summary>
    public string? Link { get; set; }
    public bool Done { get; set; }
    public IdSet Known { get; set; } = new();
    /// <summary>What the folder held before Microsoft forgot how far it had been read. What the new reading doesn't find of it may have been deleted.</summary>
    public IdSet Before { get; set; } = new();

    public void Restart()
    {
        foreach (var id in Known.All) Before.Add(id);
        (Link, Done, Known) = (null, false, new());
    }
}

/// <summary>
/// Everything a sync has to remember, folder by folder. It travels inside the cursor, because Microsoft says only that a message left a folder, not whether
/// it was moved or deleted, and says nothing at all about the time after a link has expired.
/// </summary>
internal sealed class GraphMailState
{
    const string Version = "graph1";

    /// <summary>A complete pass is under way. Whatever is moved meanwhile could be missed, so one more round follows it.</summary>
    public bool Passing { get; set; }
    /// <summary>Every message was read by its nature. A cursor from before that has it asked once which of its messages are meeting messages.</summary>
    public bool Kinds { get; set; }
    /// <summary>Messages to look up by their id: they left a folder and haven't turned up in another one, or they couldn't be read in full.</summary>
    public IdSet Sought { get; private set; } = new();
    public Dictionary<string, Reading> Folders { get; } = new(StringComparer.Ordinal);
    public int Count => Folders.Values.Sum(f => f.Known.Count);

    public string Encode(string account)
    {
        var body = new StringBuilder().Append(Owner(account)).Append('\n').Append(Passing ? '1' : '0').Append(Kinds ? "k" : "").Append('\n').Append(Sought.Pack());
        foreach (var (id, f) in Folders) body.Append('\n').Append(id).Append('\t').Append(f.Done ? 'd' : 'n').Append('\t').Append(f.Link).Append('\t').Append(f.Known.Pack()).Append('\t').Append(f.Before.Pack());
        var text = body.ToString();
        return $"{Version} {Seal(text)}\n{text}";
    }

    /// <summary>Null for anything that isn't a whole cursor of this version for this account. The sync then starts over.</summary>
    public static GraphMailState? Decode(string account, string? cursor)
    {
        if (cursor == null || cursor.IndexOf('\n') is not (> 0 and var end) || cursor[..end] != $"{Version} {Seal(cursor.AsSpan(end + 1))}") return null;
        var lines = cursor[(end + 1)..].Split('\n');
        if (lines.Length < 3 || lines[0] != Owner(account)) return null;
        var state = new GraphMailState { Passing = lines[1].StartsWith('1'), Kinds = lines[1].EndsWith('k'), Sought = new(lines[2]) };
        foreach (var line in lines.AsSpan(3))
        {
            if (line.Split('\t') is not [var id, var stage, var link, var known, var before]) return null;
            state.Folders[id] = new() { Link = link.Length > 0 ? link : null, Done = stage == "d", Known = new(known), Before = new(before) };
        }
        return state;
    }

    static string Owner(string account) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(account)), 0, 8);
    static string Seal(ReadOnlySpan<char> text) => Convert.ToHexStringLower(SHA256.HashData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(text)), 0, 8);
}
