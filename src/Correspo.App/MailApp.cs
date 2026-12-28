using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Correspo.Shell;

/// <summary>
/// Puts Correspo on Windows' list of mail apps, when the user presses the button for it. Which app opens email links is chosen in Windows and only there, so what this ends in is Windows' own page.
/// A Correspo from the Store is on the list from the start.
/// </summary>
static class MailApp
{
#if CHECKS
    /// <summary>A corner of the registry for the checks. Without one a build with checks in it writes nothing, whoever starts it.</summary>
    internal static string? Root;
    internal static Action<string>? Opened;
    static string? Base => Root;
#else
    static readonly string? Base = "Software";
#endif
    const string Link = "Correspo.Mailto", Email = "Correspo.Email", Place = @"Software\Correspo\Capabilities";

    /// <summary>Whether Windows has Correspo on its list.</summary>
    public static bool Listed { get { if (Updates.FromStore) return true; if (Base == null) return false; using var user = Registry.CurrentUser.OpenSubKey(Base + @"\RegisteredApplications"); return user?.GetValue("Correspo") != null; } }
    /// <summary>The app that opens email links now, in the words of Windows.</summary>
    public static string? Now()
    {
        uint size = 260; var name = new StringBuilder((int)size); return AssocQueryStringW(0x1000, 4, "mailto", null, name, ref size) == 0 && name.Length > 0 ? name.ToString() : null;
    }

    /// <summary>Puts it on the list, or points the list to where Correspo is now.</summary>
    public static void Put(Action<Exception> record) => Do(() =>
    {
        if (Base == null || Updates.FromStore || Environment.ProcessPath is not { } program) return; string icon = $"\"{program}\",0", classes = Base + @"\Classes\";
        Kind(Link, "Email link", Command(program)); Kind(Email, "Email", $"\"{program}\" {StartOptions.Own}\"%1\""); using (var link = Registry.CurrentUser.CreateSubKey(classes + Link)) link.SetValue("URL Protocol", "");
        using (var with = Registry.CurrentUser.CreateSubKey(classes + @".eml\OpenWithProgids")) with.SetValue(Email, "");
        using (var about = Registry.CurrentUser.CreateSubKey(Base + @"\Correspo\Capabilities"))
        {
            about.SetValue("ApplicationName", "Correspo"); about.SetValue("ApplicationDescription", "Email in browsable subject folders."); about.SetValue("ApplicationIcon", icon);
            using var links = about.CreateSubKey("UrlAssociations"); links.SetValue("mailto", Link); using var files = about.CreateSubKey("FileAssociations"); files.SetValue(".eml", Email);
        }
        using (var list = Registry.CurrentUser.CreateSubKey(Base + @"\RegisteredApplications")) list.SetValue("Correspo", Place);
        if (Base == "Software") SHChangeNotify(0x08000000, 0, 0, 0);
        void Kind(string id, string name, string command)
        {
            using var key = Registry.CurrentUser.CreateSubKey(classes + id); key.SetValue(null, name); using (var i = key.CreateSubKey("DefaultIcon")) i.SetValue(null, icon); using var open = key.CreateSubKey(@"shell\open\command"); open.SetValue(null, command);
            using var app = key.CreateSubKey("Application"); app.SetValue("ApplicationName", "Correspo"); app.SetValue("ApplicationIcon", icon);
        }
    }, record);
    static string Command(string? program) => $"\"{program}\" {StartOptions.Own}--mailto \"%1\"";
    /// <summary>A Correspo that was moved would otherwise leave links that open nothing. A copy with data of its own leaves the list to the Correspo that is on it.</summary>
    public static void Follow(Action<Exception> record)
    {
        if (Base == null || !Listed || Updates.FromStore || StartOptions.Own.Length > 0) return;
        try { using var command = Registry.CurrentUser.OpenSubKey(Base + @"\Classes\" + Link + @"\shell\open\command"); if (command?.GetValue(null) as string == Command(Environment.ProcessPath)) return; } catch (Exception ex) when (Known(ex)) { record(ex); return; }
        Put(record);
    }
    public static void Remove(Action<Exception> record) => Do(() =>
    {
        if (Base == null) return; foreach (var key in new[] { @"\Classes\" + Link, @"\Classes\" + Email, @"\Correspo\Capabilities" }) Registry.CurrentUser.DeleteSubKeyTree(Base + key, false);
        using (var with = Registry.CurrentUser.OpenSubKey(Base + @"\Classes\.eml\OpenWithProgids", true)) with?.DeleteValue(Email, false); using (var list = Registry.CurrentUser.OpenSubKey(Base + @"\RegisteredApplications", true)) list?.DeleteValue("Correspo", false);
        using (var own = Registry.CurrentUser.OpenSubKey(Base + @"\Correspo")) if (own is not { SubKeyCount: 0, ValueCount: 0 }) return; Registry.CurrentUser.DeleteSubKey(Base + @"\Correspo", false);
    }, record);
    static bool Known(Exception ex) => ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;
    static void Do(Action what, Action<Exception> record) { try { what(); } catch (Exception ex) when (Known(ex)) { record(ex); } }

    /// <summary>Opens Windows' page for Correspo, where the choice is made.</summary>
    public static void Choose(Desk desk)
    {
        Put(desk.Record); string page = Updates.FromStore ? "ms-settings:defaultapps" : "ms-settings:defaultapps?registeredAppUser=Correspo";
#if CHECKS
        Opened?.Invoke(page);
#else
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) { desk.Record(ex); desk.Say("Windows' settings didn't open. The page is Settings > Apps > Default apps > Correspo.", problem: true); }
#endif
    }
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int AssocQueryStringW(uint flags, int what, string about, string? extra, StringBuilder text, ref uint size);
    [DllImport("shell32.dll")] static extern void SHChangeNotify(int what, uint flags, nint a, nint b);
}
