using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace Correspo.Live;

/// <param name="Digest">Fingerprint of modification time, read state, flag and reply state.</param>
/// <param name="Complete">False until the item itself has been opened for its addresses and attachment names.</param>
internal readonly record struct Known(int Digest, bool Complete);

/// <summary>
/// Everything handed over so far, folder by folder. It travels inside the cursor, because Outlook reports no removals: an id that was
/// known and is no longer listed has gone. Item ids in one folder differ only in a counter at the end, so each costs a few bytes.
/// </summary>
internal sealed class SyncState
{
    // Raised whenever a header is read differently, so that Outlook is asked for its lists once more. Nothing is downloaded for that.
    const string Version = "olk2:";
    const int Check = 8;

    public Dictionary<string, Dictionary<string, Known>> Folders { get; } = new(StringComparer.Ordinal);
    public int Count => Folders.Values.Sum(f => f.Count);
    public Dictionary<string, Known> Folder(string id) => Folders.TryGetValue(id, out var f) ? f : Folders[id] = new(StringComparer.Ordinal);

    public static int Digest(DateTime? modified, int flags, int verb, int flagStatus)
    {
        ulong mix = (ulong)((modified?.Ticks ?? 0) / TimeSpan.TicksPerMillisecond) * 0x9E3779B97F4A7C15;
        mix = (mix ^ (uint)(flags & 0x9) ^ (ulong)(uint)verb << 8 ^ (ulong)(uint)flagStatus << 24) * 0xD6E8FEB86659FD93;
        return (int)(mix >> 41); // 23 bits
    }

    public string Encode(string account)
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer);
        w.Write(account);
        var filled = Folders.Where(f => f.Value.Count > 0).ToArray();
        w.Write7BitEncodedInt(filled.Length);
        foreach (var (folder, items) in filled)
        {
            Write(w, Convert.FromHexString(folder));
            var groups = items.Select(i => (Bytes: Convert.FromHexString(i.Key), i.Value))
                .Select(i => (Head: Convert.ToHexString(i.Bytes, 0, i.Bytes.Length - 8), Tail: BinaryPrimitives.ReadUInt64BigEndian(i.Bytes.AsSpan(i.Bytes.Length - 8)), i.Value))
                .GroupBy(i => i.Head).ToArray();
            w.Write7BitEncodedInt(groups.Length);
            foreach (var group in groups)
            {
                Write(w, Convert.FromHexString(group.Key));
                var sorted = group.OrderBy(i => i.Tail).ToArray();
                ulong used = sorted.Aggregate(0UL, (all, i) => all | i.Tail);
                int shift = used == 0 ? 0 : BitOperations.TrailingZeroCount(used);
                w.Write((byte)shift);
                w.Write7BitEncodedInt(sorted.Length);
                ulong last = 0;
                foreach (var (_, tail, known) in sorted)
                {
                    w.Write7BitEncodedInt64((long)((tail >> shift) - last));
                    last = tail >> shift;
                    int packed = known.Digest << 1 | (known.Complete ? 1 : 0);
                    w.Write((byte)packed); w.Write((byte)(packed >> 8)); w.Write((byte)(packed >> 16));
                }
            }
        }
        w.Flush();
        var body = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        return Version + Convert.ToBase64String([.. SHA256.HashData(body)[..Check], .. body]);
    }

    /// <summary>Null for anything that isn't a whole cursor of this version for this account. The sync then starts over.</summary>
    public static SyncState? Decode(string account, string? cursor)
    {
        if (cursor?.StartsWith(Version, StringComparison.Ordinal) != true) return null;
        try
        {
            var all = Convert.FromBase64String(cursor[Version.Length..]);
            if (all.Length < Check || !SHA256.HashData(all.AsSpan(Check))[..Check].AsSpan().SequenceEqual(all.AsSpan(0, Check))) return null;
            using var r = new BinaryReader(new MemoryStream(all, Check, all.Length - Check));
            if (r.ReadString() != account) return null;
            var state = new SyncState();
            for (int f = r.Read7BitEncodedInt(); f > 0; f--)
            {
                var items = state.Folder(Convert.ToHexString(Read(r)));
                for (int g = r.Read7BitEncodedInt(); g > 0; g--)
                {
                    var head = Read(r);
                    byte[] id = [.. head, .. new byte[8]];
                    int shift = r.ReadByte();
                    ulong last = 0;
                    for (int n = r.Read7BitEncodedInt(); n > 0; n--)
                    {
                        last += (ulong)r.Read7BitEncodedInt64();
                        BinaryPrimitives.WriteUInt64BigEndian(id.AsSpan(head.Length), last << shift);
                        int packed = r.ReadByte() | r.ReadByte() << 8 | r.ReadByte() << 16;
                        items[Convert.ToHexString(id)] = new(packed >> 1, (packed & 1) != 0);
                    }
                }
            }
            return state;
        }
        catch (Exception e) when (e is FormatException or IOException or ArgumentException or OverflowException) { return null; }
    }

    /// <summary>Whether an id can be stored in a cursor. Every MAPI entry id qualifies.</summary>
    public static bool IsId(string id) => id.Length is >= 16 and <= 2048 && id.Length % 2 == 0;

    static void Write(BinaryWriter w, byte[] bytes) { w.Write7BitEncodedInt(bytes.Length); w.Write(bytes); }
    static byte[] Read(BinaryReader r) => r.ReadBytes(r.Read7BitEncodedInt());
}
