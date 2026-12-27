namespace Correspo;

/// <param name="Id">The same for every copy of one email.</param>
internal sealed record OwnMail(long Id, DateTimeOffset Sent, MailAddress From, IReadOnlyList<MailAddress> To, string Text);

public sealed partial class Mailbox
{
    /// <summary>The user's own sent mail whose text is here, newest first. A shared mailbox is left out, because colleagues write from it as well.</summary>
    internal async Task<IReadOnlyList<(long Row, long Id)>> OwnAsync(DateTimeOffset since, CancellationToken cancel)
    {
        var own = Accounts.Where(a => !a.Shared).Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var rows = await Store.ReadAsync((db, _) => db.All("""
            SELECT m.id, m.mid, a.name FROM message m JOIN account a ON a.id = m.account
            WHERE m.date >= $1 AND m.outgoing=1 AND m.draft=0 AND m.zone=0 AND m.gone=0 AND m.notice=0 AND m.indexed=1 ORDER BY m.date DESC
            """, r => (Row: r.GetInt64(0), Id: PhraseModel.Hash(r.GetString(1)), Account: r.GetString(2)), since.UtcTicks), cancel).ConfigureAwait(false);
        return [.. rows.Where(r => own.Contains(r.Account)).Select(r => (r.Row, r.Id)).DistinctBy(r => r.Id)];
    }

    /// <summary>Those of them that a person wrote as ordinary mail. What is marked as personal, private or confidential isn't handed out.</summary>
    internal Task<List<OwnMail>> OwnAsync(IReadOnlyList<(long Row, long Id)> rows, CancellationToken cancel) => Store.ReadAsync((db, _) =>
    {
        var found = new List<OwnMail>();
        foreach (var (row, id) in rows)
        {
            if (db.Text("SELECT json FROM header WHERE id=$1", row) is not { } json || db.Text("SELECT text FROM body WHERE id=$1", row) is not { } text) continue;
            var h = Headers.Parse<MessageHeader>(json);
            // Somebody who sends on the user's behalf writes their own words.
            if (h.Kind == ItemKind.Mail && h.Sensitivity == Sensitivity.Normal && (h.Sender == null || Accounts.Any(a => a.IsSelf(h.Sender.Address)))) found.Add(new(id, h.Date, h.From, h.To, text));
        }
        return found;
    }, cancel);
}
