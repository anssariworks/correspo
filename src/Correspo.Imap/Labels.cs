namespace Correspo.Imap;

/// <summary>
/// Gmail has no folders, only labels, and one message can carry many. Here it stands in exactly one place: Trash, Spam or Drafts if it is there; the Inbox while it has that label;
/// otherwise the folder it was filed in from Correspo, then Sent, then its first label by name, then All Mail. Its other labels show as categories, and taking one of those off removes the label and nothing else.
/// </summary>
internal sealed class Labels(Folders folders, Notes notes)
{
    public const string Inbox = "\\Inbox", Sent = "\\Sent", Draft = "\\Draft";

    static string Key(ulong message) => "filed:" + message;
    /// <summary>Where the user put it, when its labels alone would say something else.</summary>
    /// <param name="Kept">The label was there before, so moving the message away again leaves it on.</param>
    public readonly record struct Filed(string Folder, bool Kept);
    public Filed? Note(ulong message) => notes[Key(message)] is { Length: > 1 } text ? new(text[1..], text[0] == '+') : null;
    public void Note(IReadOnlyCollection<(ulong Message, Filed? Filed)> places) => notes.Write(places.Select(p => (Key(p.Message), p.Filed is { } f ? (f.Kept ? "+" : "-") + f.Folder : null)), places.Select(p => Position.Gmail(p.Message)));

    static bool Own(string label) => label.Length > 0 && label[0] != '\\';
    Shelf? Folder(string label) => folders.Last.FirstOrDefault(s => s.Kind == FolderKind.Other && s.Holds && s.Path == label);
    /// <summary>The label a folder stands for. Null for the ones Gmail itself keeps.</summary>
    public string? Of(string folder) => folders.Last.FirstOrDefault(s => s.Id == folder && s.Kind == FolderKind.Other)?.Path;

    /// <summary>The folder a message is shown in.</summary>
    /// <param name="shelf">All Mail, Trash or Spam: where it really is.</param>
    public string Place(string shelf, ulong message, IReadOnlyCollection<string> labels, bool draft) => Place(shelf, labels, draft, Note(message)?.Folder);
    public string Place(string shelf, IReadOnlyCollection<string> labels, bool draft, string? filed)
    {
        if (shelf != Folders.All) return shelf;
        if (draft || labels.Contains(Draft)) return Folders.Drafts;
        if (labels.Contains(Inbox)) return Folders.Inbox;
        if (filed == Folders.All || filed == Folders.Sent && labels.Contains(Sent) || filed != null && Of(filed) is { } label && labels.Contains(label)) return filed;
        if (labels.Contains(Sent)) return Folders.Sent;
        return labels.Where(Own).Order(StringComparer.OrdinalIgnoreCase).Select(Folder).FirstOrDefault(f => f != null)?.Id ?? Folders.All;
    }

    /// <summary>Labels beside the one that is its place. A name that a list of categories can't hold is left out.</summary>
    public IEnumerable<string> Others(string place, IEnumerable<string> labels) { string? own = Of(place); return labels.Where(l => Own(l) && l != own && !l.Contains(',') && !l.Contains(';')); }

    public bool IsLabel(string name) => Folder(name) != null;

    /// <summary>What to change so that a message in All Mail stands in another place, and nothing else about it changes.</summary>
    public (List<string> Add, List<string> Remove, Filed? Note) Move(ulong message, IReadOnlyCollection<string> labels, string from, string to)
    {
        List<string> add = [], remove = [];
        if (labels.Contains(Inbox) && to != Folders.Inbox) remove.Add(Inbox);
        if (to == Folders.Inbox && !labels.Contains(Inbox)) add.Add(Inbox);
        if (Of(from) is { } left && from != to && labels.Contains(left) && Note(message) is not { Kept: true }) remove.Add(left);
        bool kept = false;
        if (Of(to) is { } target) { kept = labels.Contains(target); if (!kept) add.Add(target); }
        var after = labels.Except(remove).Concat(add).ToArray();
        // Noted only when the labels alone would lead elsewhere, or when moving it back has to spare the label.
        return (add, remove, to != Folders.Inbox && (kept || Place(Folders.All, after, false, null) != to) ? new(to, kept) : null);
    }
}
