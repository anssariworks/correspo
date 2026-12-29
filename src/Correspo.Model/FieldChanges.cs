namespace Correspo;

/// <summary>One thing a person can change in something that is kept elsewhere.</summary>
/// <param name="Of">Its value. Two that are equal count as unchanged.</param>
/// <param name="Take">The first with this one thing from the second.</param>
/// <param name="Says">How it reads in a sentence. Null for what is too long for one.</param>
/// <param name="Asks">Whether it matters what somebody else made of it. A place in an order means only "here", and a service may move the others along by itself.</param>
public sealed record Field<T>(string Name, Func<T, object?> Of, Func<T, T, T> Take, Func<T, string>? Says = null, bool Asks = true);

/// <summary>
/// The rule of <see cref="EventChanges"/> for what is made of a few plain fields. What a person changed is the difference between what was opened and what was left, and only that is put onto what is there now.
/// </summary>
public static class FieldChanges
{
    static Field<Person> Text(string name, Func<Person, string?> of, Func<Person, Person, Person> take) => new(name, p => of(p)?.Trim() ?? "", take, p => of(p)?.Trim() is { Length: > 0 } text ? $"“{text}”" : "empty");
    public static readonly Field<Person>[] Contact =
    [
        Text("Name", p => p.Address.Name, (a, b) => a with { Address = a.Address with { Name = b.Address.Name } }), Text("Email address", p => p.Address.Address, (a, b) => a with { Address = a.Address with { Address = b.Address.Address } }),
        Text("Job title", p => p.Title, (a, b) => a with { Title = b.Title }), Text("Company", p => p.Company, (a, b) => a with { Company = b.Company }), Text("Department", p => p.Department, (a, b) => a with { Department = b.Department }),
        Text("Phone", p => p.Phone, (a, b) => a with { Phone = b.Phone }), Text("Notes", p => p.Notes, (a, b) => a with { Notes = b.Notes })
    ];
    public static readonly Field<MailRule>[] Rule =
    [
        new("Name", r => r.Name.Trim(), (a, b) => a with { Name = b.Name }, r => $"“{r.Name.Trim()}”"), new("On or off", r => r.Enabled, (a, b) => a with { Enabled = b.Enabled }), new("Place in the order", r => r.Order, (a, b) => a with { Order = b.Order }, Asks: false),
        new("What a message has to be like", r => r.When, (a, b) => a with { When = b.When }), new("The exceptions", r => r.Except is { Nothing: false } except ? except : null, (a, b) => a with { Except = b.Except }), new("What the rule does", r => r.Then, (a, b) => a with { Then = b.Then })
    ];
    public static readonly Field<AutomaticReplies>[] Replies =
    [
        new("When they are on", r => (r.Mode, r.Start, r.End), (a, b) => a with { Mode = b.Mode, Start = b.Start, End = b.End }), new("Who outside gets one", r => r.Audience, (a, b) => a with { Audience = b.Audience }),
        new("The text for your organisation", r => r.InternalHtml, (a, b) => a with { InternalHtml = b.InternalHtml }), new("The text for everyone else", r => r.ExternalHtml, (a, b) => a with { ExternalHtml = b.ExternalHtml })
    ];

    /// <summary>What is there now with what was changed here. Throws a <see cref="ChangeClash{T}"/> where the same was changed elsewhere, each to something else.</summary>
    public static T Onto<T>(T opened, T left, T now, Field<T>[] fields) where T : class
    {
        var changed = fields.Where(f => !Equals(f.Of(opened), f.Of(left))).ToList(); var mine = changed.Aggregate(now, (all, f) => f.Take(all, left));
        var both = changed.Where(f => f.Asks && !Equals(f.Of(opened), f.Of(now)) && !Equals(f.Of(left), f.Of(now))).ToList();
        return both.Count == 0 ? mine : throw new ChangeClash<T>([.. both.Select(f => (f.Name, f.Says?.Invoke(now), f.Says?.Invoke(left)))], mine, now);
    }
}

/// <summary>The same thing was changed elsewhere since it was opened. Nothing has been stored.</summary>
/// <param name="both">What it is, how it is now, and how it was left here.</param>
/// <param name="mine">What is there now with everything that was changed here. Stored as a change to <paramref name="now"/>, it replaces what was done elsewhere.</param>
public sealed class ChangeClash<T>(IReadOnlyList<(string Name, string? Now, string? Mine)> both, T mine, T now) : MailException(MailError.Conflict, "It was changed somewhere else while it was open here.")
{
    public IReadOnlyList<(string Name, string? Now, string? Mine)> Both { get; } = both;
    public T Mine { get; } = mine;
    public T Now { get; } = now;
}
