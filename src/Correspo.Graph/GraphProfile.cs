using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>Who signed in, as the organisation knows them. Empty text for whatever it doesn't say.</summary>
public sealed record Profile(string Id, string Name, string Title, string Mobile, string Address);

public static class GraphProfile
{
    /// <param name="handler">Null for Microsoft itself. Checks pass a stand-in.</param>
    public static Task<Profile> ReadAsync(ICredentials who, HttpMessageHandler? handler, CancellationToken cancel) => Told(async () =>
    {
        using var client = new GraphClient(who, TimeProvider.System, handler);
        return await ReadAsync(client, cancel).ConfigureAwait(false);
    });
    internal static async Task<Profile> ReadAsync(GraphClient client, CancellationToken cancel)
    {
        var me = await client.GetAsync("me?$select=id,givenName,surname,displayName,jobTitle,mobilePhone,mail,userPrincipalName", cancel).ConfigureAwait(false);
        var name = string.Join(' ', new[] { Known(me, "givenName"), Known(me, "surname") }.OfType<string>());
        return new Profile(Text(me, "id"), name.Length > 0 ? name : Text(me, "displayName").Trim(), Text(me, "jobTitle").Trim(), Text(me, "mobilePhone").Trim(), Known(me, "mail") ?? Text(me, "userPrincipalName").Trim());
    }
}
