using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Correspo.Graph.Said;

namespace Correspo.Graph;

/// <summary>People the user works with, the organisation's directory, and the user's own contacts.</summary>
internal sealed class GraphPeople(GraphClient client, Account account, TimeProvider clock) : IDirectory
{
    const int Most = 500, MostContacts = 10_000, MostPictures = 500, MostPictureBytes = 1 << 20;
    const string ContactFields = "$select=id,displayName,givenName,surname,emailAddresses,jobTitle,companyName,department,mobilePhone,businessPhones,homePhones,personalNotes", Missing = "That contact no longer exists.";
    static readonly TimeSpan Shut = TimeSpan.FromHours(1), PictureKept = TimeSpan.FromHours(12);
    readonly Lock gate = new();
    readonly Dictionary<string, (byte[]? Bytes, DateTimeOffset Until)> pictures = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Pictures are an extra, so they never take all the places mail needs.</summary>
    readonly SemaphoreSlim few = new(2);
    /// <summary>Until when a list the organisation hasn't opened is left alone. Suggestions ask with every letter typed.</summary>
    readonly Dictionary<string, DateTimeOffset> closed = [];

    // Looking for people

    public Task<IReadOnlyList<Person>> FindPeopleAsync(string asked, string text, int limit, CancellationToken cancel) => Told<IReadOnlyList<Person>>(async () =>
    {
        Meant(account.Id, asked);
        limit = Math.Min(limit, Most);
        if (limit <= 0) return [];
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace("\\", "").Replace("\"", "");
        string near = $"me/people?$top={limit}&$select=displayName,scoredEmailAddresses,phones,personType,jobTitle,companyName,department", all = $"users?$top={limit}&$select=displayName,mail,jobTitle,companyName,department,mobilePhone,businessPhones";
        if (text.Length > 0)
        {
            near += "&$search=" + Uri.EscapeDataString($"\"{text}\"");
            all += "&$search=" + Uri.EscapeDataString($"\"displayName:{text}\" OR \"mail:{text}\"");
        }
        else all += "&$orderby=displayName";
        var found = await Task.WhenAll(OpenAsync("people", near, false, Acquaintance, cancel), OpenAsync("users", all, text.Length > 0, Colleague, cancel)).ConfigureAwait(false);
        if (found.All(f => f == null)) throw new MailException(MailError.AccessDenied, "Your organisation hasn't allowed Correspo to look people up. An administrator can approve it.");
        return [.. found.OfType<List<Person>>().SelectMany(p => p).Where(p => p.Address.Address.Contains('@')).DistinctBy(p => p.Address.Address, StringComparer.OrdinalIgnoreCase).Take(limit)];
    });

    /// <summary>One of the two lists, or null when the organisation keeps it closed. The other one is then enough.</summary>
    async Task<List<Person>?> OpenAsync(string list, string path, bool search, Func<JsonElement, Person> read, CancellationToken cancel)
    {
        lock (gate) if (closed.TryGetValue(list, out var until) && clock.GetUtcNow() < until) return null;
        try
        {
            using var answer = JsonDocument.Parse(await client.SendAsync(HttpMethod.Get, path, search ? Eventually : null, cancel).ConfigureAwait(false));
            return [.. List(answer.RootElement, "value").Select(read)];
        }
        catch (GraphException ex) when (ex.Error == MailError.AccessDenied) { lock (gate) closed[list] = clock.GetUtcNow() + Shut; return null; }
        catch (JsonException ex) { throw new MailException(MailError.Rejected, "Microsoft 365 answered with something Correspo can't read.", ex); }
    }
    /// <summary>The directory searches only for those who accept that its newest entries may be missing, and wants that said in a header. An empty body is the way to give this one request a header of its own.</summary>
    static HttpContent Eventually()
    {
        var nothing = new ByteArrayContent([]);
        nothing.Headers.TryAddWithoutValidation("ConsistencyLevel", "eventual");
        return nothing;
    }

    static Person Acquaintance(JsonElement e) => new(new(Text(e, "displayName"), List(e, "scoredEmailAddresses").Select(a => Text(a, "address")).FirstOrDefault(a => a.Contains('@')) ?? ""), Known(e, "jobTitle"), Known(e, "companyName"),
        Known(e, "department"), List(e, "phones").Select(p => Known(p, "number")).FirstOrDefault(n => n != null), Part(e, "personType") is { } type && Text(type, "class").Equals("Group", StringComparison.OrdinalIgnoreCase));
    static Person Colleague(JsonElement e) => new(new(Text(e, "displayName"), Text(e, "mail")), Known(e, "jobTitle"), Known(e, "companyName"), Known(e, "department"), Phones(e).Select(p => p.Number).FirstOrDefault());

    // Contacts

    public Task<IReadOnlyList<Person>> ContactsAsync(string asked, CancellationToken cancel) => Told<IReadOnlyList<Person>>(async () =>
    {
        Meant(account.Id, asked);
        List<Person> all = [];
        await foreach (var page in client.PagesAsync("me/contacts?$top=250&" + ContactFields, cancel).ConfigureAwait(false))
        {
            all.AddRange(List(page, "value").Select(Contact));
            if (all.Count >= MostContacts) break;
        }
        return [.. all.DistinctBy(p => p.Id).OrderBy(p => p.Address.Display, StringComparer.CurrentCultureIgnoreCase)];
    });

    static Person Contact(JsonElement e) => new(new(Known(e, "displayName") ?? "", List(e, "emailAddresses").Select(a => Text(a, "address")).FirstOrDefault(a => a.Length > 0) ?? ""), Known(e, "jobTitle"), Known(e, "companyName"),
        Known(e, "department"), Phones(e).Select(p => p.Number).FirstOrDefault(), Id: Text(e, "id"), Notes: Known(e, "personalNotes"));
    /// <summary>Every number with the field it stands in, the one to show first.</summary>
    static IEnumerable<(string Field, string Number)> Phones(JsonElement e) =>
        new[] { ("mobilePhone", Known(e, "mobilePhone") ?? "") }.Concat(new[] { "businessPhones", "homePhones" }.SelectMany(f => List(e, f).Select(p => (f, p.ValueKind == JsonValueKind.String ? p.GetString()!.Trim() : "")))).Where(p => p.Item2.Length > 0);

    public Task<Person> SaveContactAsync(string asked, Person person, CancellationToken cancel, Person? opened = null) => Told(async () =>
    {
        Meant(account.Id, asked);
        if (string.IsNullOrWhiteSpace(person.Address.Address) && string.IsNullOrWhiteSpace(person.Address.Name)) throw new MailException(MailError.Invalid, "Give the contact a name or an address.");
        if (person.Group) throw new MailException(MailError.NotSupported, "Correspo can't keep a group in your Microsoft 365 contacts.");
        if (person.Id == null)
        {
            var made = Differences(person, null);
            try { return Contact(await client.PostAsync("me/contacts", made, cancel).ConfigureAwait(false)); }
            catch (GraphException ex) when (ex.Lost)
            {
                // A second copy of a contact does little harm, but nobody asked for one.
                try { if ((await ContactsAsync(asked, cancel).ConfigureAwait(false)).FirstOrDefault(p => p with { Id = null } == person) is { } arrived) return arrived; }
                catch (MailException) { }
                throw;
            }
        }
        var path = "me/contacts/" + Id(person.Id);
        var now = await Find(() => client.GetAsync(path + "?" + ContactFields, cancel)).ConfigureAwait(false) ?? throw new MailException(MailError.NotFound, Missing);
        if (opened != null) person = FieldChanges.Onto(opened, person, Contact(now), FieldChanges.Contact);
        var changes = Differences(person, now);
        return changes.Count == 0 ? Contact(now) : Contact(await client.PatchAsync(path, changes, cancel).ConfigureAwait(false));
    });

    /// <summary>Only what the user changed. A contact can have more addresses and numbers than Correspo shows, and those stay.</summary>
    static JsonObject Differences(Person next, JsonElement? now)
    {
        var old = now is { } n ? Contact(n) : new Person(new("", "")); var changes = new JsonObject();
        void Put(string field, string? before, string? after) { if ((before ?? "") != (after?.Trim() ?? "")) changes[field] = after?.Trim() is { Length: > 0 } text ? text : null; }
        Put("jobTitle", old.Title, next.Title); Put("companyName", old.Company, next.Company); Put("department", old.Department, next.Department); Put("personalNotes", old.Notes, next.Notes);
        string name = next.Address.Name.Trim(), address = next.Address.Address.Trim();
        if (name != old.Address.Name)
        {
            // Outlook lists contacts by first and last name, and takes the last word of a full name for the last name as well.
            int at = name.LastIndexOf(' ');
            changes["displayName"] = name; changes["givenName"] = at < 0 ? name : name[..at].TrimEnd(); changes["surname"] = at < 0 ? null : name[(at + 1)..];
        }
        if (address != old.Address.Address || address.Length > 0 && name != old.Address.Name)
        {
            var all = now is { } e ? List(e, "emailAddresses").Where(a => Text(a, "address").Length > 0).Skip(1).Select(a => (JsonNode)JsonObject.Create(a)!).ToList() : [];
            if (address.Length > 0) all.Insert(0, new JsonObject { ["address"] = address, ["name"] = name.Length > 0 ? name : address });
            changes["emailAddresses"] = new JsonArray([.. all]);
        }
        string phone = next.Phone?.Trim() ?? "";
        if (phone != (old.Phone ?? ""))
        {
            string field = now is { } c ? Phones(c).Select(p => p.Field).FirstOrDefault() ?? "mobilePhone" : "mobilePhone";
            if (field == "mobilePhone") changes[field] = phone.Length > 0 ? phone : null;
            else changes[field] = new JsonArray([.. Phones(now!.Value).Where(p => p.Field == field).Skip(1).Select(p => p.Number).Prepend(phone).Where(p => p.Length > 0).Select(p => (JsonNode)p!)]);
        }
        return changes;
    }

    public Task DeleteContactAsync(string asked, string id, CancellationToken cancel) => Told(async () =>
    {
        Meant(account.Id, asked);
        try { await client.DeleteAsync("me/contacts/" + Id(id), cancel).ConfigureAwait(false); }
        catch (GraphException ex) when (ex.Error == MailError.NotFound) { throw new MailException(MailError.NotFound, Missing, ex); }
        return true;
    });

    // Pictures

    /// <summary>No picture, a picture that isn't shared and an address outside the organisation all mean null.</summary>
    public Task<byte[]?> PictureAsync(string asked, string address, CancellationToken cancel) => Told(async () =>
    {
        Meant(account.Id, asked);
        address = address.Trim();
        if (address.IndexOf('@') <= 0 || address.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\')) return null;
        if (Kept(address) is { } kept) return kept.Bytes;
        await few.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (Kept(address) is { } meanwhile) return meanwhile.Bytes;
            byte[]? bytes;
            try { bytes = await client.SendAsync(HttpMethod.Get, (account.IsSelf(address) ? "me" : "users/" + Id(address)) + "/photos/48x48/$value", null, cancel).ConfigureAwait(false); }
            catch (GraphException ex) when (ex.Status is 400 or 403 or 404) { bytes = null; }
            if (bytes is not { Length: > 0 and <= MostPictureBytes }) bytes = null;
            lock (gate)
            {
                if (pictures.Count >= MostPictures && !pictures.ContainsKey(address)) pictures.Remove(pictures.MinBy(p => p.Value.Until).Key);
                pictures[address] = (bytes, clock.GetUtcNow() + PictureKept);
            }
            return bytes;
        }
        finally { few.Release(); }
    });
    (byte[]? Bytes, DateTimeOffset Until)? Kept(string address) { lock (gate) return pictures.TryGetValue(address, out var p) && clock.GetUtcNow() < p.Until ? p : null; }
}
