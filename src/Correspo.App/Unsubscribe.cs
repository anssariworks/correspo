using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Correspo.Shell;

/// <summary>
/// The way out of a mailing list that its emails name themselves, in a line that is never shown. Nothing is sent before the user has said yes, and never from junk mail: there an answer only proves that somebody reads it.
/// </summary>
static partial class Unsubscribe
{
    /// <param name="Web">A page to do it on.</param>
    /// <param name="AtOnce">The page takes the wish itself, so nobody has to open it.</param>
    /// <param name="Mail">An email that does it.</param>
    internal sealed record Way(Uri? Web, bool AtOnce, string? Mail);
    [GeneratedRegex(@"\r?\n[ \t]+")] private static partial Regex Fold();
    [GeneratedRegex(@"<\s*([^<>]{1,4000}?)\s*>")] private static partial Regex Place();
    static string Field(string headers, string name)
    {
        foreach (var line in headers.Split('\n')) if (line.StartsWith(name, StringComparison.OrdinalIgnoreCase) && line[name.Length..].TrimStart() is [':', .. var value]) return value.Trim(); return "";
    }
    internal static Way? Of(string? headers)
    {
        if (string.IsNullOrEmpty(headers) || !headers.Contains("List-Unsubscribe", StringComparison.OrdinalIgnoreCase)) return null; headers = Fold().Replace(headers, " ");
        var places = Place().Matches(Field(headers, "List-Unsubscribe")).Select(m => Regex.Replace(m.Groups[1].Value, @"\s", "")).ToList();
        var web = places.Select(p => Uri.TryCreate(p, UriKind.Absolute, out var u) && u.UserInfo.Length == 0 ? u : null).Where(u => u?.Scheme is "https" or "http").OrderBy(u => u!.Scheme == "https" ? 0 : 1).FirstOrDefault();
        var mail = places.FirstOrDefault(p => p.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && p.Contains('@')); if (web == null && mail == null) return null;
        return new(web, web?.Scheme == "https" && Field(headers, "List-Unsubscribe-Post").Replace(" ", "").Equals("List-Unsubscribe=One-Click", StringComparison.OrdinalIgnoreCase), mail);
    }

#if CHECKS
    /// <summary>Stands in for the server. Without it a check sends nothing.</summary>
    internal static HttpMessageHandler? Server;
#endif
    /// <returns>Whether the sender has been told, or null when it now is up to the user.</returns>
    internal static async Task<bool?> RunAsync(FrameWindow window, MessageRow row, Way way)
    {
        var desk = window.Desk; string who = row.Header.From.Display;
        if (way is { AtOnce: true, Web: { } there })
        {
            if (Dialog.Ask(window, "Unsubscribe?", $"Correspo tells {there.IdnHost} that you don't want these emails from {who} any more. Nothing else is sent.", "Unsubscribe", "Cancel") != 0) return null;
            try { await PostAsync(there, desk.Work.Life); desk.Say($"{who} was told to stop. It can take a few days."); return true; }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
            {
                desk.Record(ex); desk.Say($"{who} didn't accept that.", "Open its page", () => Links.Open(window, there), problem: true); return false;
            }
        }
        if (way.Web != null) { Links.Open(window, way.Web); return null; }
        // The list knows the address it writes to, so the email goes out from there, and only when the user presses Send.
        await MailTo.ComposeAsync(window, way.Mail!, row.Key.Account); desk.Say("Send this email to unsubscribe."); return null;
    }
    static async Task PostAsync(Uri to, CancellationToken cancel)
    {
        HttpMessageHandler? server = null;
#if CHECKS
        server = Server ?? throw new HttpRequestException("No server in a check.");
#endif
        // Without a stand-in, the same guarded way pictures come: only public addresses, no cookies, and no going on to another place.
        using var client = new HttpClient(server ?? WebPictures.Handler(System.Net.Dns.GetHostAddressesAsync), server == null) { Timeout = TimeSpan.FromSeconds(20) };
        if (server == null && !WebPictures.Outside(to)) throw new HttpRequestException("Not a public web address.");
        using var ask = new HttpRequestMessage(HttpMethod.Post, to) { Content = new FormUrlEncodedContent([new("List-Unsubscribe", "One-Click")]) }; ask.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
        using var answer = await client.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, cancel); answer.EnsureSuccessStatusCode();
    }
}
