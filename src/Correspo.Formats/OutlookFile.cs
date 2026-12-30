using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Correspo.Formats;

/// <summary>
/// An email the way Outlook saves it, .msg. It is a small file system in one file, so Windows itself opens it and writes it anew. Names and places are Microsoft's: MS-OXMSG.
/// </summary>
static class OutlookFile
{
    const string Values = "__properties_version1.0", Person = "__recip_version1.0_#", Enclosed = "__attach_version1.0_#", Inner = "__substg1.0_3701000D", Bare = "__substg1.0_37010102", Names = "__nameid_version1.0";
    /// <summary>Each list of values begins with a header of its own size, and each value takes so many bytes.</summary>
    const int TopHead = 32, InnerHead = 24, PartHead = 8, Entry = 16;
    const int Hidden = 3, RecipientType = 0x0C15, Row = 0x3000, Header = 0x007D;
    /// <summary>The hidden names as one text, once for the message and once for what it was first sent as.</summary>
    static readonly int[] shown = [0x0E02, 0x0072];
    /// <summary>In an invitation: the hidden names Outlook can't write to.</summary>
    const uint Unreachable = 0x8538;
    static ReadOnlySpan<byte> Sign => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    static readonly byte[] mark = Encoding.Unicode.GetBytes(Values);

    public static bool Named(string name, string type) => name.EndsWith(".msg", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".oft", StringComparison.OrdinalIgnoreCase) || type.Equals("application/vnd.ms-outlook", StringComparison.OrdinalIgnoreCase);
    /// <summary>Old Word and Excel files begin the same way, and only an email has this place in it.</summary>
    public static bool Is(byte[] file) => file.AsSpan().StartsWith(Sign) && file.AsSpan().IndexOf(mark) >= 0;

    /// <returns>The same array when there was nothing to take out, or when Windows can't open it.</returns>
    public static byte[] Without(byte[] file, HiddenRecipients.Effort effort)
    {
        List<object> open = [];
        T Keep<T>(T thing) where T : class { open.Add(thing); return thing; }
        try
        {
            CreateILockBytesOnHGlobal(0, true, out var from); Keep(from); from.SetSize((ulong)file.Length); from.WriteAt(0, file, file.Length, out _);
            StgOpenStorageOnILockBytes(from, null, Change, 0, 0, out var root); Keep(root);
            if (!Strip(root, TopHead, Unsendable(root), effort)) return file;
            root.Commit(0);
            // What is only deleted stays in the file as unused space, and anybody can read it there. So what is left goes into a new one.
            CreateILockBytesOnHGlobal(0, true, out var to); Keep(to); StgCreateDocfileOnILockBytes(to, Change | Create, 0, out var made); Keep(made);
            root.CopyTo(0, null, 0, made); root.Stat(out var was, 1); Date(made, was.mtime); made.Commit(0);
            to.Stat(out var size, 1); var clean = new byte[size.cbSize]; to.ReadAt(0, clean, clean.Length, out int read);
            if (read != clean.Length) throw new InvalidDataException();
            // The file as a whole has such a moment too, which is only written with the very last step.
            int top = (BinaryPrimitives.ReadInt32LittleEndian(clean.AsSpan(48)) + 1) << BinaryPrimitives.ReadUInt16LittleEndian(clean.AsSpan(30)); clean.AsSpan(top + 100, 16).Clear();
            return clean;
        }
        catch (Exception e) when (e is COMException or InvalidDataException or FileNotFoundException or UnauthorizedAccessException) { return file; }
        finally { for (int i = open.Count - 1; i >= 0; i--) Marshal.ReleaseComObject(open[i]); }
    }

    /// <summary>Takes them out of one message and of every email in its files.</summary>
    static bool Strip(IStorage at, int head, int unsendable, HiddenRecipients.Effort effort)
    {
        var all = List(at); if (!all.Contains(Values)) return false;
        var values = Read(at, Values); if (values.Length < head) return false;
        bool changed = false; int left = 0, gone = 0;
        foreach (var name in all.Where(n => n.StartsWith(Person, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase))
        {
            at.OpenStorage(name, 0, Change, 0, 0, out var person); var own = Read(person, Values); int kind = Find(own, PartHead, RecipientType), row = Find(own, PartHead, Row);
            bool hidden = kind >= 0 && (BinaryPrimitives.ReadInt32LittleEndian(own.AsSpan(kind + 8)) & 0xF) == Hidden; string next = Person + left.ToString("X8", CultureInfo.InvariantCulture);
            // Those that stay close the gap, because they are found by counting.
            if (!hidden && gone > 0 && row >= 0 && BinaryPrimitives.ReadInt32LittleEndian(own.AsSpan(row + 8)) == left + gone) { BinaryPrimitives.WriteInt32LittleEndian(own.AsSpan(row + 8), left); Write(person, Values, own); }
            person.Commit(0); Marshal.ReleaseComObject(person);
            if (hidden) { at.DestroyElement(name); gone++; continue; }
            if (gone > 0) at.RenameElement(name, next);
            left++;
        }
        if (gone > 0) { BinaryPrimitives.WriteInt32LittleEndian(values.AsSpan(8), left); BinaryPrimitives.WriteInt32LittleEndian(values.AsSpan(16), left); changed = true; }

        foreach (int id in unsendable > 0 ? [.. shown, unsendable] : shown)
            foreach (int type in (int[])[0x001F, 0x001E])
            {
                string place = Place(id, type); if (!all.Contains(place) || !Read(at, place).AsSpan().ContainsAnyExcept((byte)0, (byte)' ')) continue;
                at.DestroyElement(place); changed = true;
                if (Find(values, head, id) is >= 0 and var entry) values = [.. values[..entry], .. values[(entry + Entry)..]];
            }
        foreach (int type in (int[])[0x001F, 0x001E])
        {
            string place = Place(Header, type); if (!all.Contains(place)) continue;
            var code = type == 0x001F ? Encoding.Unicode : Encoding.Latin1; var text = code.GetString(Read(at, place)); var clean = HiddenRecipients.Lines(text);
            if (ReferenceEquals(clean, text)) continue;
            var bytes = code.GetBytes(clean); Write(at, place, bytes); Size(values, head, Header, bytes.Length + (type == 0x001F ? 2 : 1)); changed = true;
        }

        foreach (var name in all.Where(n => n.StartsWith(Enclosed, StringComparison.OrdinalIgnoreCase)))
        {
            at.OpenStorage(name, 0, Change, 0, 0, out var part); bool here = false; var inside = List(part);
            if (inside.Contains(Inner))
            {
                // An email in an email. A drawing or a table that Word put in lies in the same place, and has no list of values.
                part.OpenStorage(Inner, 0, Change, 0, 0, out var inner); if (here = effort.Left > 0 && Strip(inner, InnerHead, unsendable, effort)) inner.Commit(0); Marshal.ReleaseComObject(inner);
            }
            else if (inside.Contains(Bare))
            {
                string Say(int id) => inside.Contains(Place(id, 0x001F)) ? Encoding.Unicode.GetString(Read(part, Place(id, 0x001F))) : inside.Contains(Place(id, 0x001E)) ? Encoding.Latin1.GetString(Read(part, Place(id, 0x001E))) : "";
                string called = Say(0x3707) is { Length: > 0 } full ? full : Say(0x3704), type = Say(0x370E);
                if (HiddenRecipients.Concerns(called.TrimEnd('\0'), type.TrimEnd('\0')))
                {
                    var bytes = Read(part, Bare); var clean = HiddenRecipients.Without(called.TrimEnd('\0'), type.TrimEnd('\0'), bytes, effort);
                    if (here = !ReferenceEquals(clean, bytes)) { Write(part, Bare, clean); var own = Read(part, Values); Size(own, PartHead, 0x3701, clean.Length); Write(part, Values, own); }
                }
            }
            if (here) { part.Commit(0); changed = true; }
            Marshal.ReleaseComObject(part);
        }
        if (changed) Write(at, Values, values);
        return changed;
    }

    /// <summary>Where a value with a number of its own lies in this file. Each file gives such values its own places.</summary>
    static int Unsendable(IStorage root)
    {
        if (!List(root).Contains(Names)) return 0;
        root.OpenStorage(Names, 0, Look, 0, 0, out var names); const string list = "__substg1.0_00030102";
        try
        {
            var all = List(names).Contains(list) ? Read(names, list) : [];
            for (int i = 0; i + 8 <= all.Length; i += 8) if (BinaryPrimitives.ReadUInt32LittleEndian(all.AsSpan(i)) == Unreachable && (all[i + 4] & 1) == 0) return 0x8000 + i / 8;
            return 0;
        }
        finally { Marshal.ReleaseComObject(names); }
    }

    /// <summary>Windows notes the moment of writing on every place in the file. Without that the same email leaves the same way every time.</summary>
    static void Date(IStorage at, FILETIME when)
    {
        foreach (var (name, kind) in Elements(at)) if (kind == 1) { at.OpenStorage(name, 0, Change, 0, 0, out var inner); Date(inner, when); inner.Commit(0); Marshal.ReleaseComObject(inner); at.SetElementTimes(name, ref when, ref when, ref when); }
        at.SetElementTimes(null, ref when, ref when, ref when);
    }

    static string Place(int id, int type) => $"__substg1.0_{id:X4}{type:X4}";
    static int Find(byte[] values, int head, int id) { for (int i = head; i + Entry <= values.Length; i += Entry) if (BinaryPrimitives.ReadUInt16LittleEndian(values.AsSpan(i + 2)) == id) return i; return -1; }
    static void Size(byte[] values, int head, int id, int size) { if (Find(values, head, id) is >= 0 and var at) BinaryPrimitives.WriteInt32LittleEndian(values.AsSpan(at + 8), size); }

    static HashSet<string> List(IStorage at) => Elements(at).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    static List<(string Name, int Kind)> Elements(IStorage at)
    {
        var found = new List<(string, int)>(); at.EnumElements(0, 0, 0, out var all);
        try { while (all.Next(1, out var one, out uint got) == 0 && got == 1) found.Add((one.pwcsName, one.type)); } finally { Marshal.ReleaseComObject(all); }
        return found;
    }
    static byte[] Read(IStorage at, string name)
    {
        at.OpenStream(name, 0, Look, 0, out var stream);
        try
        {
            stream.Stat(out var size, 1); var bytes = new byte[size.cbSize]; if (bytes.Length == 0) return bytes;
            nint read = Marshal.AllocCoTaskMem(4);
            try { stream.Read(bytes, bytes.Length, read); return Marshal.ReadInt32(read) == bytes.Length ? bytes : throw new InvalidDataException(); } finally { Marshal.FreeCoTaskMem(read); }
        }
        finally { Marshal.ReleaseComObject(stream); }
    }
    static void Write(IStorage at, string name, byte[] bytes)
    {
        at.OpenStream(name, 0, Change, 0, out var stream);
        try { stream.SetSize(bytes.Length); if (bytes.Length > 0) stream.Write(bytes, bytes.Length, 0); stream.Commit(0); } finally { Marshal.ReleaseComObject(stream); }
    }

    internal const uint Look = 0x10, Change = 0x12, Create = 0x1000;
    [DllImport("ole32.dll", PreserveSig = false)] internal static extern void CreateILockBytesOnHGlobal(nint memory, [MarshalAs(UnmanagedType.Bool)] bool release, out ILockBytes bytes);
    [DllImport("ole32.dll", PreserveSig = false)] internal static extern void StgOpenStorageOnILockBytes(ILockBytes bytes, IStorage? priority, uint mode, nint exclude, uint reserved, out IStorage storage);
    [DllImport("ole32.dll", PreserveSig = false)] internal static extern void StgCreateDocfileOnILockBytes(ILockBytes bytes, uint mode, uint reserved, out IStorage storage);
    [ComImport, Guid("0000000A-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ILockBytes
    {
        void ReadAt(ulong at, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] bytes, int count, out int read);
        void WriteAt(ulong at, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] bytes, int count, out int written);
        void Flush(); void SetSize(ulong size); void LockRegion(ulong at, ulong count, uint type); void UnlockRegion(ulong at, ulong count, uint type); void Stat(out STATSTG about, uint flag);
    }
    [ComImport, Guid("0000000B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IStorage
    {
        void CreateStream([MarshalAs(UnmanagedType.LPWStr)] string name, uint mode, uint reserved1, uint reserved2, out IStream stream);
        void OpenStream([MarshalAs(UnmanagedType.LPWStr)] string name, nint reserved1, uint mode, uint reserved2, out IStream stream);
        void CreateStorage([MarshalAs(UnmanagedType.LPWStr)] string name, uint mode, uint reserved1, uint reserved2, out IStorage storage);
        void OpenStorage([MarshalAs(UnmanagedType.LPWStr)] string name, nint priority, uint mode, nint exclude, uint reserved, out IStorage storage);
        void CopyTo(uint count, Guid[]? exclude, nint names, IStorage to);
        void MoveElementTo([MarshalAs(UnmanagedType.LPWStr)] string name, IStorage to, [MarshalAs(UnmanagedType.LPWStr)] string newName, uint flags);
        void Commit(uint flags); void Revert(); void EnumElements(uint reserved1, nint reserved2, uint reserved3, out IEnumSTATSTG all);
        void DestroyElement([MarshalAs(UnmanagedType.LPWStr)] string name); void RenameElement([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        void SetElementTimes([MarshalAs(UnmanagedType.LPWStr)] string? name, ref FILETIME created, ref FILETIME read, ref FILETIME changed); void SetClass(ref Guid id); void SetStateBits(uint bits, uint mask); void Stat(out STATSTG about, uint flag);
    }
    [ComImport, Guid("0000000D-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumSTATSTG { [PreserveSig] int Next(uint count, out STATSTG one, out uint got); void Skip(uint count); void Reset(); void Clone(out IEnumSTATSTG copy); }
}
