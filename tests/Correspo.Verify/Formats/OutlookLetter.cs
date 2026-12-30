using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using static Correspo.Formats.OutlookFile;

namespace Correspo.Verify;

/// <summary>A made-up email in Outlook's own form, written and read place by place after Microsoft's description of it. The real ones were laid beside it once, on 29 December 2026.</summary>
sealed class OutlookLetter
{
    public (int Type, string Name)[] People = [];
    public string Shown = "", Lines = "", Unreachable = "";
    public (string Name, byte[]? Bytes, OutlookLetter? Letter)[] Files = [];
    /// <summary>What the file says about the number of its people, and the number each of them has.</summary>
    public (int Next, int Count) Counted; public int[] Numbers = [];

    public byte[] Write()
    {
        CreateILockBytesOnHGlobal(0, true, out var bytes); StgCreateDocfileOnILockBytes(bytes, Change | Create, 0, out var root);
        root.CreateStorage("__nameid_version1.0", Change | Create, 0, 0, out var names);
        // The second of the values with a number of their own, so its place is 8001.
        Put(names, "__substg1.0_00030102", [1, 0, 0, 0, 6, 0, 0, 0, 0x38, 0x85, 0, 0, 6, 0, 1, 0]); Marshal.ReleaseComObject(names);
        Fill(root, 32); root.Commit(0); Marshal.ReleaseComObject(root);
        bytes.Stat(out var size, 1); var all = new byte[size.cbSize]; bytes.ReadAt(0, all, all.Length, out _); Marshal.ReleaseComObject(bytes); return all;
    }
    void Fill(IStorage at, int head)
    {
        var values = new byte[head]; Number(values, 8, People.Length); Number(values, 12, Files.Length); Number(values, 16, People.Length); Number(values, 20, Files.Length);
        var list = new List<byte>(values);
        Text(at, list, 0x0037, "Letter"); Text(at, list, 0x0E02, Shown); if (Lines.Length > 0) Text(at, list, 0x007D, Lines); if (Unreachable.Length > 0) Text(at, list, 0x8001, Unreachable);
        for (int i = 0; i < People.Length; i++)
        {
            at.CreateStorage($"__recip_version1.0_#{i:X8}", Change | Create, 0, 0, out var person); var own = new List<byte>(new byte[8]);
            Value(own, 0x0C15, 3, People[i].Type); Value(own, 0x3000, 3, i); Text(person, own, 0x3001, People[i].Name); Put(person, "__properties_version1.0", [.. own]); person.Commit(0); Marshal.ReleaseComObject(person);
        }
        for (int i = 0; i < Files.Length; i++)
        {
            at.CreateStorage($"__attach_version1.0_#{i:X8}", Change | Create, 0, 0, out var part); var own = new List<byte>(new byte[8]); Text(part, own, 0x3707, Files[i].Name);
            if (Files[i].Letter is { } letter) { part.CreateStorage("__substg1.0_3701000D", Change | Create, 0, 0, out var inner); letter.Fill(inner, 24); inner.Commit(0); Marshal.ReleaseComObject(inner); Value(own, 0x3701, 0x0D, -1); }
            else { Put(part, "__substg1.0_37010102", Files[i].Bytes!); Value(own, 0x3701, 0x0102, Files[i].Bytes!.Length); }
            Put(part, "__properties_version1.0", [.. own]); part.Commit(0); Marshal.ReleaseComObject(part);
        }
        Put(at, "__properties_version1.0", [.. list]);
    }
    static void Text(IStorage at, List<byte> list, int id, string text) { var bytes = Encoding.Unicode.GetBytes(text); Put(at, $"__substg1.0_{id:X4}001F", bytes); Value(list, id, 0x001F, bytes.Length + 2); }
    static void Value(List<byte> list, int id, int type, int value) { var entry = new byte[16]; Number(entry, 0, id << 16 | type); Number(entry, 4, 6); Number(entry, 8, value); list.AddRange(entry); }
    static void Number(byte[] bytes, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), value);
    static void Put(IStorage at, string name, byte[] bytes) { at.CreateStream(name, Change | Create, 0, 0, out var stream); if (bytes.Length > 0) stream.Write(bytes, bytes.Length, 0); stream.Commit(0); Marshal.ReleaseComObject(stream); }

    public static OutlookLetter Read(byte[] file)
    {
        CreateILockBytesOnHGlobal(0, true, out var bytes); bytes.SetSize((ulong)file.Length); bytes.WriteAt(0, file, file.Length, out _); StgOpenStorageOnILockBytes(bytes, null, Change, 0, 0, out var root);
        var letter = Told(root, 32); Marshal.ReleaseComObject(root); Marshal.ReleaseComObject(bytes); return letter;
    }
    static OutlookLetter Told(IStorage at, int head)
    {
        var values = Get(at, "__properties_version1.0")!; var letter = new OutlookLetter { Counted = (BitConverter.ToInt32(values, 8), BitConverter.ToInt32(values, 16)), Shown = Words(at, 0x0E02), Lines = Words(at, 0x007D), Unreachable = Words(at, 0x8001) };
        var people = new List<(int, string)>(); var numbers = new List<int>(); var files = new List<(string, byte[]?, OutlookLetter?)>();
        for (int i = 0; Inside(at, $"__recip_version1.0_#{i:X8}") is { } person; i++) { var own = Get(person, "__properties_version1.0")!; people.Add((BitConverter.ToInt32(own, 16), Words(person, 0x3001))); numbers.Add(BitConverter.ToInt32(own, 32)); Marshal.ReleaseComObject(person); }
        for (int i = 0; Inside(at, $"__attach_version1.0_#{i:X8}") is { } part; i++)
        {
            var inner = Inside(part, "__substg1.0_3701000D"); files.Add((Words(part, 0x3707), Get(part, "__substg1.0_37010102"), inner == null ? null : Told(inner, 24)));
            if (inner != null) Marshal.ReleaseComObject(inner); Marshal.ReleaseComObject(part);
        }
        letter.People = [.. people]; letter.Numbers = [.. numbers]; letter.Files = [.. files]; return letter;
    }
    static IStorage? Inside(IStorage at, string name) { try { at.OpenStorage(name, 0, Change, 0, 0, out var inner); return inner; } catch (FileNotFoundException) { return null; } catch (COMException) { return null; } }
    static byte[]? Get(IStorage at, string name)
    {
        System.Runtime.InteropServices.ComTypes.IStream stream; try { at.OpenStream(name, 0, Correspo.Formats.OutlookFile.Look, 0, out stream); } catch (Exception e) when (e is FileNotFoundException or COMException) { return null; }
        stream.Stat(out var size, 1); var bytes = new byte[size.cbSize]; if (bytes.Length > 0) stream.Read(bytes, bytes.Length, 0); Marshal.ReleaseComObject(stream); return bytes;
    }
    static string Words(IStorage at, int id) => Encoding.Unicode.GetString(Get(at, $"__substg1.0_{id:X4}001F") ?? []).TrimEnd('\0');
}
