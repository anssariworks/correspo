using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>Automatic replies, which Exchange keeps and sends itself.</summary>
internal sealed class GraphReplies(GraphClient client, Account account, TimeProvider clock) : IAutomaticReplies
{
    readonly string own = account.Id;

    public Task<AutomaticReplies> AutomaticRepliesAsync(string account, CancellationToken cancel) => Told(async () =>
    {
        Meant(own, account);
        return Read(await client.GetAsync("me/mailboxSettings/automaticRepliesSetting", cancel).ConfigureAwait(false));
    });

    AutomaticReplies Read(JsonElement e)
    {
        var mode = Text(e, "status").ToLowerInvariant() switch { "alwaysenabled" => AutoReplyMode.On, "scheduled" => AutoReplyMode.Scheduled, _ => AutoReplyMode.Off };
        // Exchange fills in some start and end even when nobody chose any, so they count only for a schedule.
        DateTimeOffset? At(string name) => mode == AutoReplyMode.Scheduled && Part(e, name) is { } time ? EventTimes.Moment(time) is { } moment ? TimeZoneInfo.ConvertTime(moment, clock.LocalTimeZone) : null : null;
        return new(mode, At("scheduledStartDateTime"), At("scheduledEndDateTime"), Text(e, "internalReplyMessage"), Text(e, "externalReplyMessage"),
            Text(e, "externalAudience").ToLowerInvariant() switch { "all" => ExternalAudience.Everyone, "contactsonly" => ExternalAudience.Contacts, _ => ExternalAudience.None });
    }

    public Task<AutomaticReplies> SetAutomaticRepliesAsync(string account, AutomaticReplies value, CancellationToken cancel, AutomaticReplies? opened = null) => Told(async () =>
    {
        Meant(own, account);
        if (opened != null) value = FieldChanges.Onto(opened, value, (await AutomaticRepliesAsync(account, cancel).ConfigureAwait(false)).At(clock.GetUtcNow()), FieldChanges.Replies);
        if (value.Mode == AutoReplyMode.Scheduled && (value.Start is not { } start || value.End is not { } end || end <= start))
            throw new MailException(MailError.Invalid, "Choose a start and a later end for scheduled automatic replies.");
        var setting = new JsonObject
        {
            ["status"] = value.Mode switch { AutoReplyMode.On => "alwaysEnabled", AutoReplyMode.Scheduled => "scheduled", _ => "disabled" },
            ["externalAudience"] = value.Audience switch { ExternalAudience.Everyone => "all", ExternalAudience.Contacts => "contactsOnly", _ => "none" },
            ["internalReplyMessage"] = value.InternalHtml, ["externalReplyMessage"] = value.ExternalHtml
        };
        // UTC names one moment, whatever zone the mailbox or this PC is set to.
        static JsonObject Utc(DateTimeOffset moment) => new() { ["dateTime"] = moment.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture), ["timeZone"] = "UTC" };
        if (value.Mode == AutoReplyMode.Scheduled) (setting["scheduledStartDateTime"], setting["scheduledEndDateTime"]) = (Utc(value.Start!.Value), Utc(value.End!.Value));
        var kept = await client.PatchAsync("me/mailboxSettings", new JsonObject { ["automaticRepliesSetting"] = setting }, cancel).ConfigureAwait(false);
        return Part(kept, "automaticRepliesSetting") is { } now ? Read(now) : value;
    });
}
