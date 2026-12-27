using System.Net.Sockets;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace Correspo.Imap;

/// <summary>The server answered with something that can't be understood. Asking for less at a time shows which message it is.</summary>
internal sealed class UnreadableException(Exception inner) : Exception("The mail server's answer couldn't be read.", inner);

/// <summary>Turns what went wrong into one sentence. A server's own words are never passed on, because they may name people or accounts.</summary>
internal static class Failures
{
    /// <summary>The connection is gone, whatever was going on.</summary>
    public static bool Broken(Exception ex) => ex is IOException or SocketException or ProtocolException or ServiceNotConnectedException or ServiceNotAuthenticatedException or ObjectDisposedException;

    public static MailException Offline(string server, Exception? cause = null) => cause switch
    {
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain } => new(MailError.Offline, $"{server} wasn't found. Check the internet connection and the name of the server.", cause),
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => new(MailError.Offline, $"{server} doesn't accept connections right now. Check the port number if this goes on.", cause),
        OperationCanceledException => new(MailError.Offline, $"{server} is taking too long to answer. Correspo will try again."),
        _ => new(MailError.Offline, $"{server} can't be reached. Check the internet connection.")
    };

    /// <summary>What a server said when it didn't let the user in.</summary>
    /// <param name="host">The server's address, which tells the two services that have a way of their own.</param>
    public static MailException Refused(string server, string said, string host, bool token, Advice? advice)
    {
        bool At(string domain) => host.EndsWith(domain, StringComparison.OrdinalIgnoreCase);
        bool Says(params string[] words) => words.Any(w => said.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (Says("[UNAVAILABLE]", "[INUSE]", "[LIMIT]", "temporar", "Too many simultaneous", "too many login attempts", "Too many bad auth", "try again later", "454 ", "421 ")) return new(MailError.Offline, $"{server} doesn't let anyone in right now. Correspo will try again.");
        string text = Says("disabled for your domain") ? "Your organisation has switched off access for mail programs. Its administrator can switch it on."
            : Says("basic authentication is disabled") || At(".office365.com") || At(".outlook.com") ? "Microsoft no longer lets mail programs in with a password. Add this account as Microsoft 365 or Outlook.com instead."
            // Yandex doesn't say which of the two it is, so the user hears of both.
            : Says("or IMAP is disabled") ? advice?.Wrong ?? $"{server} didn't let Correspo in. Either the address or the password is wrong, or IMAP is switched off in the settings of your mail service."
            : Says("not enabled for IMAP", "IMAP access is disabled", "IMAP is disabled", "IMAP disabled", "yet to enable IMAP") ? advice?.Off ?? $"IMAP is switched off for this account. Switch it on in the settings of {(At(".gmail.com") ? "Gmail, under Forwarding and POP/IMAP" : "your mail service")}, then try again."
            : Says("Application-specific password", "app password") ? advice?.NeedsApp ?? $"{server} wants an app password instead of the normal one. Make one in the security settings of the account."
            : Says("web browser", "WEBALERT") ? $"{server} wants you to sign in once in a web browser. Do that, then try again."
            : token ? $"{server} no longer accepts the sign-in. Sign in again."
            : advice?.Wrong ?? $"{server} didn't accept the address or the password. Check both, then sign in again.";
        return new(MailError.SignInRequired, text);
    }

    /// <summary>A command the server understood and turned down. Gmail reports too much traffic as a full mailbox, so the words count before the code.</summary>
    public static MailException Command(ImapCommandException ex)
    {
        bool Says(params string[] words) => words.Any(w => ex.ResponseText?.Contains(w, StringComparison.OrdinalIgnoreCase) == true);
        return ex.IsTransient || ex.ErrorType == CommandErrorType.LimitExceeded || Says("bandwidth", "throttl", "try again", "temporar") ? new(MailError.Offline, "The mail service is busy. Correspo will try again.")
            : ex.ErrorType == CommandErrorType.QuotaExceeded || Says("quota") ? new(MailError.TooLarge, "The mailbox is full. Delete something first.")
            : ex.ErrorType == CommandErrorType.PermissionDenied || Says("permission", "read-only") ? new(MailError.AccessDenied, "The mail service doesn't allow this change.")
            : ex.ErrorType == CommandErrorType.AlreadyExists ? new(MailError.Conflict, "There's already a folder with that name here.")
            : ex.ErrorType == CommandErrorType.NotFound ? new(MailError.NotFound, NoFolder)
            : new(MailError.Rejected, "The mail service refused this.");
    }

    public const string NoFolder = "That folder no longer exists.";
    public static readonly string Gone = "This message is no longer where it was.";
    public static MailException Missing() => new(MailError.NotFound, Gone);
}
