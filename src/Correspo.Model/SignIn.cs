namespace Correspo;

/// <summary>What a mail service asks for before it answers.</summary>
/// <param name="Token">True for a short-lived token from the service's own sign-in page. False for a password the user made for this app.</param>
public sealed record MailCredential(string User, string Secret, bool Token)
{
    /// <summary>Never the secret, so a log or an error message can't carry it.</summary>
    public override string ToString() => Token ? "token" : "password";
}

/// <summary>Keeps one account signed in. A provider asks before it connects and never learns how the answer is kept.</summary>
public interface ICredentials
{
    /// <param name="renew">The service refused the last answer, so a kept one won't do.</param>
    /// <exception cref="MailException">SignInRequired when only the user can go on. Offline when the sign-in service can't be reached.</exception>
    Task<MailCredential> GetAsync(bool renew, CancellationToken cancel);
}
