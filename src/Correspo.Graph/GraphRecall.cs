using System.Text.Json;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>
/// Outlook's recall, asked for from here. The request is one of Microsoft's previews: some mailboxes don't know it yet, which says nothing about the message.
/// Microsoft takes the request, works on it for up to a day, and tells the sender in a mail of its own how it went. No program can ask for the results.
/// </summary>
internal sealed class GraphRecall(GraphClient client, GraphMailFolders tree, GraphMailNotes notes, Account owner, TimeProvider clock)
{
    const string Sent = "https://graph.microsoft.com/beta/me/mailFolders/sentitems/messages/", Unknown = "Microsoft 365 doesn't let other programs recall messages in this mailbox yet. Your message wasn't changed.";
    static readonly TimeSpan Working = TimeSpan.FromHours(24);
    static readonly string fields = "$select=id,isDraft,parentFolderId,webLink&" + Extra.Expand(Extra.Class);
    static readonly string[] web = ["outlook.office.com", "outlook.office365.com", "outlook.live.com"], personal = ["outlook.com", "hotmail.com", "live.com", "msn.com"];
    /// <summary>This mailbox doesn't know the request. It isn't tried again before the next start.</summary>
    volatile bool missing;

    /// <summary>Microsoft offers recall to work and school accounts. A personal one with an address of another kind is noticed by where its mail is shown.</summary>
    public bool Offered => !personal.Contains(owner.Address.Domain, StringComparer.OrdinalIgnoreCase);

    public async Task<string?> ObstacleAsync(MessageKey sent, CancellationToken cancel)
    {
        if (await FindAsync(sent, cancel).ConfigureAwait(false) is not { } m) return "That message is no longer in the mailbox.";
        if (Yes(m, "isDraft")) return "This message hasn't been sent yet.";
        if (!Offered || Page(m)?.IdnHost == "outlook.live.com") return "Microsoft offers recall only for work and school accounts, not for personal ones.";
        if (GraphMailMapping.Kind(Extra.Get(m, Extra.Class), Text(m, "@odata.type"), "") != ItemKind.Mail) return "Meeting messages can't be recalled. Cancel or update the meeting instead.";
        if (notes[sent.Id]?.Recalled is { } asked && clock.GetUtcNow() - asked < Working) return "A recall was already requested for this message. Microsoft 365 goes on trying for 24 hours and sends you the results by mail.";
        if (Text(m, "parentFolderId") != await tree.StandardAsync(FolderKind.Sent, cancel).ConfigureAwait(false)) return "Microsoft 365 recalls only what is in Sent Items. Move the message back there first.";
        return missing ? throw new MailException(MailError.NotSupported, Unknown) : null;
    }

    public async Task<RecallStatus> RequestAsync(MessageKey sent, CancellationToken cancel)
    {
        if (await ObstacleAsync(sent, cancel).ConfigureAwait(false) is { } why) throw new MailException(MailError.Rejected, why);
        try { await client.SendAsync(HttpMethod.Post, Sent + Id(sent.Id) + "/recall", null, cancel, GraphClient.LastingIds).ConfigureAwait(false); }
        catch (GraphException ex) when (ex.Unknown) { missing = true; throw new MailException(MailError.NotSupported, Unknown, ex); }
        catch (GraphException ex) when (ex.Lost) { throw new MailException(ex.Error, "The connection broke off, so it isn't certain that the recall was requested. If it was, a report from Microsoft arrives within a few minutes.", ex); }
        var now = clock.GetUtcNow();
        // The recall is under way, whether or not this PC can remember it.
        try { notes.Change([sent.Id], (_, note) => note with { Recalled = now }); } catch (MailException) { }
        return Requested(sent, now);
    }

    public RecallStatus? Status(MessageKey sent) => notes[sent.Id]?.Recalled is { } asked ? Requested(sent, asked) : null;
    static RecallStatus Requested(MessageKey sent, DateTimeOffset asked) => new(sent.Id, sent, asked, []) { ByMail = true };

    /// <summary>The message in Outlook on the web. Only Microsoft's own addresses for that are used.</summary>
    public async Task<Uri?> PageAsync(MessageKey sent, CancellationToken cancel) => await FindAsync(sent, cancel).ConfigureAwait(false) is { } m ? Page(m) : null;
    static Uri? Page(JsonElement m) => Uri.TryCreate(Text(m, "webLink"), UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps && page.IsDefaultPort && page.UserInfo.Length == 0 && web.Contains(page.IdnHost, StringComparer.OrdinalIgnoreCase) ? page : null;

    Task<JsonElement?> FindAsync(MessageKey sent, CancellationToken cancel) => Find(() => client.GetAsync($"me/messages/{Id(sent.Id)}?{fields}", cancel, GraphClient.LastingIds));
}
