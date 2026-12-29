using System.Net;
using MailKit.Security;

namespace Correspo.Imap;

/// <summary>How a connection is protected. None is only for a server on this PC, and refused for any other.</summary>
public enum Encryption { Tls, StartTls, None }

public sealed record MailServer(string Host, int Port, Encryption Security)
{
    /// <summary>The name to sign in with here, where it isn't the account's.</summary>
    public string? User { get; init; }
    /// <summary>The certificate this server showed the first time, as its SHA-256. It counts only for a server on this PC, such as Proton Mail Bridge, which makes its own.</summary>
    public string? Certificate { get; init; }
    /// <summary>A name could be made to point elsewhere, so only the number of this PC counts.</summary>
    internal bool Here => IPAddress.TryParse(Host, out var address) && IPAddress.IsLoopback(address);
    internal SecureSocketOptions Protection => Security switch
    {
        Encryption.Tls => SecureSocketOptions.SslOnConnect,
        Encryption.StartTls => SecureSocketOptions.StartTls,
        _ when Here => SecureSocketOptions.None,
        _ => throw new MailException(MailError.Invalid, "Correspo only signs in over an encrypted connection.")
    };
}

/// <summary>What to tell people about one service when it doesn't let them in. Where a sentence is missing, the general one is used.</summary>
/// <param name="Name">What its servers are called in a sentence.</param>
/// <param name="Away">For a program on this PC that has to be running.</param>
public sealed record Advice(string Name, string? Wrong = null, string? NeedsApp = null, string? Off = null, string? Away = null);

public sealed record ImapSettings(MailServer Incoming, MailServer Outgoing, bool Gmail)
{
    public Advice? Advice { get; init; }
    /// <summary>The service puts what was sent into Sent by itself, a moment after it took it.</summary>
    public bool FilesSent { get; init; }
    public static ImapSettings Google { get; } = new(new("imap.gmail.com", 993, Encryption.Tls), new("smtp.gmail.com", 465, Encryption.Tls), true);
}
