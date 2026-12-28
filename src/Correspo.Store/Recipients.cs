namespace Correspo;

/// <summary>People written to before. Each use adds one point and points halve every 30 days, so habit and recency both count.</summary>
internal sealed class Recipients(TimeProvider clock)
{
    const int Limit = 2000;
    static readonly TimeSpan halfLife = TimeSpan.FromDays(30);
    static readonly char[] separators = [' ', '.', '_', '-', '@', '+', ',', '\'', '(', ')', '"'];

    sealed record Entry(MailAddress Person, double Score, long Last)
    {
        public readonly string Name = Folding.Fold(Person.Name), Address = Folding.Fold(Person.Address);
        public readonly string[] Parts = Folding.Fold(Person.Name + " " + Person.Address).Split(separators, StringSplitOptions.RemoveEmptyEntries);
        public double At(long now) => Score * Math.Pow(0.5, Math.Max(0, now - Last) / (double)halfLife.Ticks);
    }

    readonly Dictionary<string, Entry> people = new(StringComparer.OrdinalIgnoreCase);

    public void Load(Db db)
    {
        lock (people)
            foreach (var entry in db.All("SELECT address, name, score, last FROM recipient", r => new Entry(new(r.GetString(1), r.GetString(0)), r.GetDouble(2), r.GetInt64(3))))
                people[entry.Person.Address] = entry;
    }

    public IReadOnlyList<MailAddress> Everyone() { lock (people) return [.. people.Values.Select(e => e.Person)]; }

    public IReadOnlyList<MailAddress> Find(string text, int limit)
    {
        string wanted = Folding.Fold(text);
        string[] words = wanted.Split(separators, StringSplitOptions.RemoveEmptyEntries);
        if (limit <= 0 || (words.Length == 0 && wanted.Length > 0)) return [];
        long now = clock.GetUtcNow().UtcTicks;
        lock (people)
            return people.Values.Where(Matches).OrderByDescending(e => e.At(now)).ThenByDescending(e => e.Last).ThenBy(e => e.Person.Address, StringComparer.OrdinalIgnoreCase)
                .Take(limit).Select(e => e.Person).ToArray();

        // Once there is an @, only the address counts. Otherwise every word starts a part of the name or address, in any order.
        bool Matches(Entry e) => wanted.Contains('@')
            ? e.Address.StartsWith(wanted, StringComparison.Ordinal)
            : e.Name.StartsWith(wanted, StringComparison.Ordinal) || words.All(w => e.Parts.Any(p => p.StartsWith(w, StringComparison.Ordinal)));
    }

    /// <returns>The write that makes this permanent.</returns>
    public Action<Db> Remember(IEnumerable<MailAddress> used)
    {
        long now = clock.GetUtcNow().UtcTicks;
        var saved = new List<Entry>();
        var dropped = new List<string>();
        lock (people)
        {
            foreach (var person in used.Select(p => new MailAddress((p.Name ?? "").Trim(), (p.Address ?? "").Trim())).DistinctBy(p => p.Address, StringComparer.OrdinalIgnoreCase))
            {
                if (person.Address.IndexOf('@') is not > 0) continue;
                people.TryGetValue(person.Address, out var known);
                // A bare address, or a name that only repeats it, must not replace a proper name.
                bool named = person.Name.Length > 0 && !person.Same(person.Name);
                var entry = new Entry(named || known == null ? person : known.Person, (known?.At(now) ?? 0) + 1, now);
                people[person.Address] = entry;
                saved.Add(entry);
            }
            if (people.Count > Limit)
                foreach (var weak in people.Values.OrderBy(e => e.At(now)).Take(people.Count - Limit).ToArray()) { people.Remove(weak.Person.Address); dropped.Add(weak.Person.Address); }
        }
        return db =>
        {
            foreach (var e in saved)
                db.Run("INSERT OR REPLACE INTO recipient(address, name, score, last) VALUES($1, $2, $3, $4)", e.Person.Address.ToLowerInvariant(), e.Person.Name, e.Score, e.Last);
            foreach (string address in dropped) db.Run("DELETE FROM recipient WHERE address=$1", address.ToLowerInvariant());
        };
    }

    public Action<Db> Forget(string address)
    {
        lock (people) people.Remove(address.Trim());
        return db => db.Run("DELETE FROM recipient WHERE address=$1", address.Trim().ToLowerInvariant());
    }
}
