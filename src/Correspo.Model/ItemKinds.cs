namespace Correspo;

/// <summary>What a message is, by what it says about itself. The subject is never asked: it is worded in the language of whoever sent it, and people begin subjects with the same words.</summary>
public static class ItemKinds
{
    /// <param name="type">The message class that Exchange and Outlook give every item, such as IPM.Note.</param>
    public static ItemKind OfClass(string type)
    {
        bool Starts(string prefix) => type.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (type.Length == prefix.Length || type[prefix.Length] == '.');
        if (Starts("REPORT")) return type.EndsWith(".IPNRN", StringComparison.OrdinalIgnoreCase) || type.EndsWith(".IPNNRN", StringComparison.OrdinalIgnoreCase) ? ItemKind.ReadReceipt : ItemKind.DeliveryReport;
        if (Starts("IPM.Schedule.Meeting.Request")) return ItemKind.MeetingRequest;
        if (Starts("IPM.Schedule.Meeting.Canceled")) return ItemKind.MeetingCancelled;
        // Answers, and what a calendar says besides: that somebody passed the invitation on, for example.
        if (Starts("IPM.Schedule.Meeting")) return ItemKind.MeetingResponse;
        if (Starts("IPM.Outlook.Recall")) return ItemKind.RecallRequest;
        return Starts("IPM.Recall.Report") ? ItemKind.RecallReport : ItemKind.Mail;
    }

    /// <param name="method">The method of a text/calendar part, as RFC 5546 names them. A calendar that is only published asks nobody anything, so it is mail.</param>
    public static ItemKind OfMethod(string? method) => method?.Trim().ToUpperInvariant() switch
    {
        "REQUEST" or "ADD" => ItemKind.MeetingRequest, "CANCEL" => ItemKind.MeetingCancelled, "REPLY" or "COUNTER" or "DECLINECOUNTER" or "REFRESH" => ItemKind.MeetingResponse, _ => ItemKind.Mail
    };
}
