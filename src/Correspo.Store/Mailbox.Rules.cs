namespace Correspo;

public sealed partial class Mailbox
{
    public Task<RuleFind> FitsAsync(MailRule rule, string account, string folder, CancellationToken cancel) => Store.ReadAsync((db, token) =>
    {
        var own = Accounts.FirstOrDefault(a => a.Id == account) ?? throw new MailException(MailError.NotFound, "This account is no longer here.");
        List<MessageHeader> fit = []; int looked = 0, unclear = 0;
        foreach (var (row, version, read) in db.All("""
            SELECT m.id, m.version, m.indexed FROM message m JOIN account a ON a.id = m.account JOIN folder f ON f.id = m.folder
            WHERE a.name=$1 AND f.name=$2 AND f.account=a.id AND m.gone=0 AND m.draft=0 ORDER BY m.date DESC
            """, r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2) == 1), account, folder))
        {
            token.ThrowIfCancellationRequested(); looked++;
            var header = headers.Get(db, row, version);
            switch (RuleMatch.Fits(rule, new(header, () => read ? db.Text("SELECT text FROM body WHERE id=$1", row) : null, own.IsSelf))) { case true: fit.Add(header); break; case null: unclear++; break; }
        }
        HashSet<string> there = rule.Then.CopyTo is not { } copy || fit.Count == 0 ? [] : [.. db.All("""
            SELECT m.mid FROM message m JOIN account a ON a.id = m.account JOIN folder f ON f.id = m.folder WHERE a.name=$1 AND f.name=$2 AND f.account=a.id AND m.gone=0
            """, r => r.GetString(0), account, copy)];
        return new RuleFind(fit, fit.Where(h => h.InternetMessageId.Length > 0 && there.Contains(Chains.CleanId(h.InternetMessageId))).Select(h => h.Key).ToHashSet(), looked, unclear, db.Number("SELECT complete FROM account WHERE name=$1", account) == 1);
    }, cancel);
}
