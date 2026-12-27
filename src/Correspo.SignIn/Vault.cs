using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Correspo.SignIn;

/// <summary>What keeps an account signed in. Exactly one of the two: the token of the service's own page, or a password.</summary>
internal sealed record Secret(string? Refresh, string? Password)
{
    public override string ToString() => "secret";
}

/// <summary>Passwords and tokens, encrypted by Windows for this user on this PC. A copy of the file is of no use to anybody else.</summary>
public sealed class Vault(string folder)
{
    string FileOf(string id) => Path.Combine(folder, id + ".key");
    static byte[] Purpose(string id) => Encoding.UTF8.GetBytes("Correspo account " + id);

    internal void Save(string id, Secret secret)
    {
        Directory.CreateDirectory(folder); string file = FileOf(id), part = file + ".new";
        File.WriteAllBytes(part, Protect(JsonSerializer.SerializeToUtf8Bytes(secret), Purpose(id), true)); File.Move(part, file, true);
    }
    /// <summary>Null when there is none, or when it was made for another user or PC.</summary>
    internal Secret? Load(string id)
    {
        try { return File.Exists(FileOf(id)) ? JsonSerializer.Deserialize<Secret>(Protect(File.ReadAllBytes(FileOf(id)), Purpose(id), false)) : null; }
        catch (Exception ex) when (ex is Win32Exception or JsonException or IOException or UnauthorizedAccessException) { return null; }
    }
    public void Remove(string id) => File.Delete(FileOf(id));
    public bool Has(string id) => Load(id) != null;

    [StructLayout(LayoutKind.Sequential)] struct Blob { public int Size; public nint Data; }
    [DllImport("crypt32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptProtectData(ref Blob data, nint description, ref Blob entropy, nint reserved, nint prompt, int flags, out Blob result);
    [DllImport("crypt32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptUnprotectData(ref Blob data, nint description, ref Blob entropy, nint reserved, nint prompt, int flags, out Blob result);
    [DllImport("kernel32.dll")] static extern nint LocalFree(nint memory);

    static byte[] Protect(byte[] bytes, byte[] purpose, bool on)
    {
        const int Silent = 1;
        var data = GCHandle.Alloc(bytes, GCHandleType.Pinned); var extra = GCHandle.Alloc(purpose, GCHandleType.Pinned);
        try
        {
            Blob from = new() { Size = bytes.Length, Data = data.AddrOfPinnedObject() }, entropy = new() { Size = purpose.Length, Data = extra.AddrOfPinnedObject() };
            if (!(on ? CryptProtectData(ref from, 0, ref entropy, 0, 0, Silent, out var made) : CryptUnprotectData(ref from, 0, ref entropy, 0, 0, Silent, out made))) throw new Win32Exception(Marshal.GetLastPInvokeError());
            try { var result = new byte[made.Size]; Marshal.Copy(made.Data, result, 0, made.Size); return result; } finally { LocalFree(made.Data); }
        }
        finally { data.Free(); extra.Free(); if (on) Array.Clear(bytes); }
    }
}
