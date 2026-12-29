using System.Text.Json;
using System.Text.RegularExpressions;

namespace Correspo.SignIn;

/// <summary>Who Correspo is to a sign-in service. Neither value is a password: Google calls the second one a secret and says itself that a desktop app can't keep it.</summary>
/// <param name="Tenant">The Microsoft organisation the registration belongs to, "consumers" for one that is only for private accounts, or "common" for one that is open to all.</param>
public sealed record Registration(string Client, string? Secret = null, string? Tenant = null)
{
    public const string Private = "consumers";
}

/// <summary>
/// The registrations this copy of Correspo signs in with. A published Correspo brings its own beside the program. A company or a careful person can use theirs, which is kept in the profile and comes first.
/// </summary>
public sealed partial class Registrations(string profile, string? program = null)
{
    /// <param name="Personal">Microsoft keeps private accounts apart. A company's registration doesn't let them in, so they have one of their own.</param>
    sealed record Kept(Registration? Microsoft, Registration? Google, Registration? Personal);
    static readonly JsonSerializerOptions json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    readonly string own = Path.Combine(profile, "sign-in.json"), shipped = Path.Combine(program ?? AppContext.BaseDirectory, "sign-in.json");

    /// <param name="personal">For a private Microsoft account such as Outlook.com. A registration that is open to all serves those too.</param>
    public Registration? For(MailService service, bool personal = false) => Of(Load(own), service, personal) ?? Of(Load(shipped), service, personal);
    public bool Own(MailService service, bool personal = false) => Of(Load(own), service, personal) != null;
    public void Save(MailService service, Registration? registration, bool personal = false)
    {
        if (registration != null && Problem(service, registration) is { } why) throw new MailException(MailError.Invalid, why);
        // One registration may not be lost because another one was saved at a bad moment.
        var now = SafeFile.Read<Kept>(own, json, out bool held) ?? new(null, null, null); if (held) throw new MailException(MailError.Invalid, "Another program holds the file with the registrations at the moment. Try again in a minute.");
        now = service != MailService.Microsoft ? now with { Google = registration } : personal ? now with { Personal = registration } : now with { Microsoft = registration };
        SafeFile.Write(own, now, json);
    }
    /// <summary>What is wrong with a registration as it was typed or pasted, in one sentence, or null.</summary>
    public static string? Problem(MailService service, Registration r) => service switch
    {
        MailService.Microsoft when !Guid.TryParseExact(r.Client, "D", out _) => "The application ID has 36 characters, such as 00000000-0000-0000-0000-000000000000. It is on the Overview page of the registration.",
        MailService.Microsoft when r.Tenant is { Length: > 0 } t && !Guid.TryParseExact(t, "D", out _) && !Domain().IsMatch(t) && t is not ("common" or "organizations" or "consumers") => "The directory ID isn't complete. It is on the Overview page, just below the application ID.",
        MailService.Google when !r.Client.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal) => "The client ID ends with .apps.googleusercontent.com.",
        MailService.Google when string.IsNullOrWhiteSpace(r.Secret) => "Google gives a second value with the client ID. It is needed too.",
        MailService.Other => "Only Microsoft and Google need a registration.",
        _ => null
    };
    static Registration? Of(Kept kept, MailService service, bool personal) => (service switch
    {
        MailService.Microsoft when personal => (kept.Personal ?? (kept.Microsoft is { Tenant: null or "" or "common" or Registration.Private } open ? open : null)) is { } r ? r with { Tenant = Registration.Private } : null,
        MailService.Microsoft => kept.Microsoft, MailService.Google => kept.Google, _ => null
    }) is { Client.Length: > 0 } found && Problem(service, found) == null ? found : null;
    static Kept Load(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Kept>(File.ReadAllText(file), json) ?? new(null, null, null) : new(null, null, null); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(null, null, null); }
    }
    [GeneratedRegex(@"^[a-z0-9-]+(\.[a-z0-9-]+)+\z", RegexOptions.IgnoreCase)] private static partial Regex Domain();
}
