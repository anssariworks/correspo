using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Correspo.Shell;

/// <param name="Profile">Private folder for settings, indexes, drafts and the practice service.</param>
/// <param name="MailTo">A mailto: link to compose from, or null.</param>
/// <param name="File">A saved email to open, or null.</param>
/// <param name="Signature">The file of a company signature to take in, or null. It lets a company hand its signature out together with the app.</param>
/// <param name="EmailOf">A file whose email is wanted, or null.</param>
public sealed record StartOptions(string Profile, string? MailTo = null, string? File = null, string? Signature = null, string? EmailOf = null)
{
    public static string DefaultProfile =>
#if CHECKS
        // An installer and an updater start the program in their own way. This keeps every such start away from the real mail.
        Environment.GetEnvironmentVariable("CORRESPO_PROFILE") ??
#endif
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Correspo");
    public static StartOptions Parse(string[] args)
    {
        string profile = DefaultProfile; string? mail = null, file = null, signature = null, of = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--profile" && i + 1 < args.Length) profile = Path.GetFullPath(args[++i]);
            else if (args[i] == "--mailto" && i + 1 < args.Length) mail = Mail(args[++i]);
            else if (args[i] == "--company-signature" && i + 1 < args.Length) signature = Path.GetFullPath(args[++i]);
            else if (args[i] == "--email-of" && i + 1 < args.Length) of = Wanted(args[++i]);
            else if (args[i].StartsWith(Asking, StringComparison.Ordinal)) of = Wanted(args[i][Asking.Length..]);
            else if (Mail(args[i]) is { } link) mail ??= link;
            else file ??= Message(args[i]);
        }
        return new(profile, mail, file, signature, of);
    }
    /// <summary>What a command that Windows keeps has to say so that it opens the same data again. Empty for the usual place. Without it a link clicked for a copy with data of its own would open the real mail.</summary>
    public static string Own => Updates.Again is [_, { } profile] ? $"--profile \"{Path.TrimEndingDirectorySeparator(profile)}\" " : "";
    /// <summary>What a second start hands to the first.</summary>
    public string? Handover => MailTo ?? File ?? (EmailOf == null ? null : Asking + EmailOf);
    const string Asking = "email-of:";
    static string? Wanted(string value) => value.Length is > 0 and < 32000 && !value.Contains('\0') && Path.IsPathFullyQualified(value) ? value : null;
    static string? Message(string value) => value.Length < 32000 && !value.Contains('\0') && AttachedMessage.IsFile(value) ? Path.GetFullPath(value) : null;
    static string? Mail(string value) => value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && value.Length < 32000 ? value : null;
}

/// <summary>One running window per profile. A second start hands its link or file to the first and leaves.</summary>
internal sealed class Launch : IDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly string name;
    readonly Mutex instance;
    readonly FileStream? held;
    public bool Primary { get; }
    /// <summary>The same person has Correspo open in another Windows session, for example over Remote Desktop. Two of them would each send what waits in the Outbox.</summary>
    public bool Elsewhere { get; }
    public Launch(string profile)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(profile).ToUpperInvariant())))[..16];
        name = $"Correspo-{WindowsIdentity.GetCurrent().User!.Value}-{Process.GetCurrentProcess().SessionId}-{hash}";
        instance = new Mutex(false, @"Local\" + name, out bool first);
        Primary = first; if (!first) return;
        // One that is just closing lets go of it in a moment.
        for (int i = 0; held == null && i < 30; i++)
            try { held = new FileStream(Path.Combine(profile, "in-use"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        Elsewhere = held == null;
    }
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint id);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint id);
    public void Forward(string? link)
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        pipe.Connect(4000);
        if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint id)) AllowSetForegroundWindow(id);
        pipe.Write(Encoding.UTF8.GetBytes(link ?? ""));
    }
    public async Task ListenAsync(Action<StartOptions> open)
    {
        var token = stop.Token;
        var data = new byte[131073];
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(3000);
                int n = 0;
                while (n < data.Length)
                {
                    int more = await pipe.ReadAsync(data.AsMemory(n), timeout.Token);
                    if (more == 0) break;
                    n += more;
                }
                if (n < data.Length) open(StartOptions.Parse([Encoding.UTF8.GetString(data, 0, n)]));
            }
            catch (OperationCanceledException) { }
            catch (IOException) { try { await Task.Delay(150, token); } catch (OperationCanceledException) { } }
            catch (UnauthorizedAccessException) { return; }
        }
    }
    public void Dispose() { stop.Cancel(); held?.Dispose(); instance.Dispose(); }
}
