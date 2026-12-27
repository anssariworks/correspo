using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Correspo.Imap;

/// <summary>What the last sync saw of one message, so that a change can be told from an echo.</summary>
/// <param name="Marks">Stands for flags, keywords and labels. The two lowest bits say unread and, on Gmail, in the Inbox.</param>
/// <param name="Gmail">Gmail's own number of the message. Zero elsewhere.</param>
internal readonly record struct Known(uint Marks, ulong Gmail)
{
    public const uint Unread = 1, Inbox = 2;
}

internal sealed class Shelved(uint validity)
{
    public uint Validity { get; } = validity;
    /// <summary>The next number the server would give when this was read. Everything from here on is new.</summary>
    public uint Next { get; set; }
    public ulong Change { get; set; }
    /// <summary>False while older messages are still to be fetched.</summary>
    public bool Complete { get; set; }
    public Dictionary<uint, Known> Items { get; } = [];
}

/// <summary>
/// Everything a sync has to remember, packed into the cursor. Nothing of it is kept elsewhere, so the index and the cursor can't disagree. About ten bytes for each message on Gmail, two on other servers.
/// </summary>
internal sealed class SyncState(bool gmail)
{
    const byte Version = 1;
    string Mark => gmail ? "gmail:" : "imap:";

    public Dictionary<string, Shelved> Shelves { get; } = new(StringComparer.Ordinal);
    /// <summary>Items that are gone from where they were. They are reported only after everything new was looked at, because a moved message turns up elsewhere.</summary>
    public HashSet<string> Leaving { get; } = new(StringComparer.Ordinal);
    /// <summary>Messages the server couldn't describe.</summary>
    public HashSet<string> Vague { get; } = new(StringComparer.Ordinal);
    /// <summary>How far the local notes were followed that change how a message looks here.</summary>
    public long Touched { get; set; }
    /// <summary>Gmail's labels at the last look. When one is gone, the messages that carried it are looked at again.</summary>
    public HashSet<string> Tags { get; } = new(StringComparer.Ordinal);
    /// <summary>Counts the windows of flags that were compared, for servers that can't list what changed.</summary>
    public int Turn { get; set; }

    public string Write()
    {
        using var output = new MemoryStream();
        using (var packed = new DeflateStream(output, CompressionLevel.Fastest, true))
        using (var w = new BinaryWriter(packed, Encoding.UTF8))
        {
            w.Write(Version); w.Write7BitEncodedInt(Turn); w.Write(Touched);
            w.Write7BitEncodedInt(Tags.Count); foreach (var tag in Tags) w.Write(tag);
            foreach (var keys in new[] { Leaving, Vague }) { w.Write7BitEncodedInt(keys.Count); foreach (var key in keys) w.Write(key); }
            w.Write7BitEncodedInt(Shelves.Count);
            foreach (var (id, shelf) in Shelves)
            {
                w.Write(id); w.Write(shelf.Validity); w.Write(shelf.Next); w.Write(shelf.Change); w.Write(shelf.Complete);
                var items = shelf.Items.OrderBy(i => i.Key).ToArray();
                w.Write7BitEncodedInt(items.Length);
                uint uid = 0; ulong number = 0;
                foreach (var (next, _) in items) { w.Write7BitEncodedInt64(next - uid); uid = next; }
                foreach (var (_, known) in items) w.Write(known.Marks);
                if (gmail) foreach (var (_, known) in items) { w.Write7BitEncodedInt64(unchecked((long)(known.Gmail - number))); number = known.Gmail; }
            }
        }
        var bytes = output.ToArray();
        return Mark + Convert.ToBase64String([.. SHA256.HashData(bytes).AsSpan(0, 8), .. bytes]);
    }

    /// <summary>Null for a cursor that is missing, damaged or another service's. Then everything is read afresh.</summary>
    public static SyncState? Read(string? cursor, bool gmail)
    {
        var state = new SyncState(gmail);
        if (cursor == null || !cursor.StartsWith(state.Mark, StringComparison.Ordinal)) return null;
        try
        {
            var bytes = Convert.FromBase64String(cursor[state.Mark.Length..]);
            if (bytes.Length < 8 || !SHA256.HashData(bytes.AsSpan(8)).AsSpan(0, 8).SequenceEqual(bytes.AsSpan(0, 8))) return null;
            using var packed = new DeflateStream(new MemoryStream(bytes, 8, bytes.Length - 8), CompressionMode.Decompress);
            using var r = new BinaryReader(packed, Encoding.UTF8);
            if (r.ReadByte() != Version) return null;
            state.Turn = r.Read7BitEncodedInt(); state.Touched = r.ReadInt64();
            for (int i = r.Read7BitEncodedInt(); i > 0; i--) state.Tags.Add(r.ReadString());
            foreach (var keys in new[] { state.Leaving, state.Vague }) for (int i = r.Read7BitEncodedInt(); i > 0; i--) keys.Add(r.ReadString());
            for (int i = r.Read7BitEncodedInt(); i > 0; i--)
            {
                string id = r.ReadString();
                var shelf = state.Shelves[id] = new(r.ReadUInt32()) { Next = r.ReadUInt32(), Change = r.ReadUInt64(), Complete = r.ReadBoolean() };
                var uids = new uint[r.Read7BitEncodedInt()]; var marks = new uint[uids.Length];
                uint uid = 0; ulong number = 0;
                for (int n = 0; n < uids.Length; n++) uids[n] = uid += (uint)r.Read7BitEncodedInt64();
                for (int n = 0; n < uids.Length; n++) marks[n] = r.ReadUInt32();
                for (int n = 0; n < uids.Length; n++) shelf.Items[uids[n]] = new(marks[n], gmail ? number += unchecked((ulong)r.Read7BitEncodedInt64()) : 0);
            }
            return state;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or ArgumentException or OverflowException) { return null; }
    }
}
