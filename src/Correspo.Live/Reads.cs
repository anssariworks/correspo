using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Correspo.Live;

/// <summary>
/// The only place that calls into Outlook. A name that isn't listed here is refused before Outlook hears about it, and the call flags
/// used can only fetch a value or run a listed method, so a property can't be assigned even by mistake.
/// Every COM object handed out is released when the scope ends.
/// </summary>
internal sealed class Reads : IDisposable
{
    static readonly FrozenSet<string> Properties = FrozenSet.Create(StringComparer.Ordinal,
        "Stores", "Accounts", "Count", "StoreID", "DisplayName", "ExchangeStoreType", "DeliveryStore", "SmtpAddress", "CurrentUser",
        "AddressEntry", "PropertyAccessor", "Folders", "DefaultItemType", "Columns", "EndOfTable", "Recipients", "ReplyRecipients",
        "Attachments", "HTMLBody", "RTFBody", "Body", "MemberCount", "Type");
    static readonly FrozenSet<string> Methods = FrozenSet.Create(StringComparer.Ordinal,
        "Item", "GetRootFolder", "GetDefaultFolder", "GetFolderFromID", "GetItemFromID", "GetAddressEntryFromID", "GetProperty", "GetProperties",
        "GetTable", "GetArray", "GetMember");

    /// <summary>Member names are English whatever the regional settings, and a custom region has no number COM understands.</summary>
    static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    readonly List<object> held = [];

    /// <summary>The MAPI session. It is kept for the whole attachment, so the caller releases it.</summary>
    public static object? Session(object application) => Invoke(application, "Session", BindingFlags.GetProperty);

    public object? Get(object target, string property) =>
        Properties.Contains(property) ? Hold(Invoke(target, property, BindingFlags.GetProperty)) : throw Refused(property);

    public object? Call(object target, string method, params object?[] args) =>
        Methods.Contains(method) ? Hold(Invoke(target, method, BindingFlags.InvokeMethod, args)) : throw Refused(method);

    public object Object(object target, string property) => Get(target, property) ?? throw new COMException(null, Hr.NotFound);
    public object Fetch(object target, string method, params object?[] args) => Call(target, method, args) ?? throw new COMException(null, Hr.NotFound);
    public int Count(object collection) => Get(collection, "Count") as int? ?? 0;

    /// <summary>Several MAPI properties in one round trip. A property that is absent or unreadable comes back as null.</summary>
    public object?[] Values(object target, string[] tags)
    {
        var found = Fetch(Object(target, "PropertyAccessor"), "GetProperties", new object?[] { tags.ToArray<object>() }) as Array;
        var values = new object?[tags.Length];
        if (found == null) return values;
        int low = found.GetLowerBound(0);
        for (int i = 0; i < values.Length && i < found.Length; i++) values[i] = found.GetValue(low + i) is var v && (v is DBNull || Hr.IsErrorValue(v)) ? null : v;
        return values;
    }

    /// <summary>One MAPI property, or null when the object doesn't have it. Refusals and lost connections still surface.</summary>
    public object? Value(object target, string tag)
    {
        try { return Call(Object(target, "PropertyAccessor"), "GetProperty", tag); }
        catch (Exception e) when (Hr.IsAbsent(e)) { return null; }
    }

    /// <summary>A private snapshot table over a folder. Choosing columns and order shapes this snapshot only, never the folder's own view.</summary>
    public object Table(object folder, string[] columns)
    {
        var table = Fetch(folder, "GetTable");
        var list = Object(table, "Columns");
        Hold(Invoke(list, "RemoveAll", BindingFlags.InvokeMethod));
        foreach (var column in columns) Hold(Invoke(list, "Add", BindingFlags.InvokeMethod, column));
        return table;
    }
    public void NewestFirst(object table, string field) => Invoke(table, "Sort", BindingFlags.InvokeMethod, field, true);

    /// <summary>An embedded message has no byte property, so Outlook has to export it. The file lives in a private random folder for the length of this call.</summary>
    public byte[] Export(object attachment)
    {
        var folder = Directory.CreateTempSubdirectory("correspo-");
        try
        {
            var path = Path.Combine(folder.FullName, Path.GetRandomFileName());
            Invoke(attachment, "SaveAsFile", BindingFlags.InvokeMethod, path);
            return File.ReadAllBytes(path);
        }
        finally { Erase(folder.FullName); }
    }

    static void Erase(string folder)
    {
        for (int attempt = 0; ; attempt++)
            try { Directory.Delete(folder, true); return; }
            catch (Exception e) when (attempt < 20 && e is IOException or UnauthorizedAccessException)
            {
                if (e is DirectoryNotFoundException) return;
                Thread.Sleep(50); // a virus scanner can hold a new file for a moment
            }
    }

    static object? Invoke(object target, string name, BindingFlags kind, params object?[] args)
    {
        try { return target.GetType().InvokeMember(name, kind, null, target, args, English) is var value and not DBNull ? value : null; }
        catch (TargetInvocationException e) when (e.InnerException != null) { throw e.InnerException; }
    }

    object? Hold(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) held.Add(value);
        return value;
    }

    static InvalidOperationException Refused(string name) => new("Correspo never uses this Outlook member: " + name);

    public void Dispose()
    {
        for (int i = held.Count - 1; i >= 0; i--) Release(held[i]);
        held.Clear();
    }
    public static void Release(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }
}

/// <summary>Attaches to the classic Outlook that is already open. There is deliberately no way to start one.</summary>
internal static class RunningOutlook
{
    [DllImport("ole32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int CLSIDFromProgID(string progId, out Guid clsid);
    [DllImport("oleaut32.dll", ExactSpelling = true)]
    static extern int GetActiveObject(in Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object? active);

    public static Guid? ClassId() => CLSIDFromProgID("Outlook.Application", out var id) >= 0 ? id : null;
    public static object? Attach() =>
        ClassId() is { } id && OutlookProvider.IsRunning() && GetActiveObject(id, IntPtr.Zero, out var active) >= 0 ? active : null;
}

/// <summary>What the HRESULTs from COM and MAPI mean to a reader.</summary>
internal static class Hr
{
    public const int NotFound = unchecked((int)0x8004010F), Disconnected = unchecked((int)0x80010108);

    public static bool IsDisconnected(Exception e) => e is InvalidComObjectException || (uint)e.HResult is
        0x800706BA or 0x800706BE or 0x80010108 or 0x80010007 or 0x80010012 or 0x800401FD;
    public static bool IsBusy(Exception e) => (uint)e.HResult is 0x80010001 or 0x8001010A or 0x80010002;
    public static bool IsDenied(Exception e) => (uint)e.HResult is 0x80070005 or 0x80004004 or 0x80040113;
    /// <summary>The object exists but has no such property or member. Outlook's report and meeting items lack several mail members.</summary>
    public static bool IsAbsent(Exception e) => e is MissingMemberException || (uint)e.HResult is 0x8004010F or 0x80040102 or 0x80020003 or 0x80020006;
    public static bool IsTooBig(Exception e) => e is OutOfMemoryException || (uint)e.HResult is 0x8007000E;

    /// <summary>GetProperties reports a missing property as an error number in its place.</summary>
    public static bool IsErrorValue(object? value) => value is int i && ((uint)i & 0xFFFF0000) is 0x80040000 or 0x80070000 or 0x80020000;

    /// <summary>Plain sentences only. The original text can quote mailbox content, so it is dropped and just the code is kept.</summary>
    public static MailException Explain(Exception e)
    {
        if (e is MailException known) return known;
        string code = $" (code {(uint)e.HResult:X8})";
        var cause = new COMException("Outlook reported an error" + code, e.HResult);
        if (IsDisconnected(e)) return new(MailError.Offline, "Classic Outlook closed or stopped responding. Open it again and Correspo will reconnect.", cause);
        if (IsBusy(e)) return new(MailError.Timeout, "Outlook is busy, perhaps with an open dialog. Correspo will try again.", cause);
        if (IsDenied(e)) return new(MailError.AccessDenied, "Outlook did not allow Correspo to read this. That is decided by Outlook and your organisation, so it isn't available here.", cause);
        if (IsTooBig(e)) return new(MailError.TooLarge, "Outlook could not hand over something this large. Open it in Outlook instead.", cause);
        return (uint)e.HResult switch
        {
            0x8004010F or 0x80040107 or 0x8004010A or 0x80040102 => new(MailError.NotFound, "Outlook no longer has this item. It may have been moved or removed.", cause),
            0x80040115 or 0x80040111 or 0x8004011D or 0x80040600 => new(MailError.Offline, "Outlook can't reach this mailbox at the moment.", cause),
            _ => new(MailError.Rejected, "Outlook could not complete this read" + code + ".", cause)
        };
    }
}
