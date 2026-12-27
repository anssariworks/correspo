using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Correspo.Verify.GraphMail;

sealed class Place(string id, string name, string? parent)
{
    public string Id = id, Name = name;
    public string? Parent = parent;
    public string Type = "";
    /// <summary>Rises whenever the service forgets how far this folder had been read.</summary>
    public int Age;
    /// <summary>Items that are counted and aren't mail.</summary>
    public int Others;
}

sealed partial class FakeGraph
{
    /// <summary>Where deleted messages wait before they are gone. It isn't listed with the other folders.</summary>
    public const string Recoverable = "recoverableitemsdeletions";
    // The ids of the standard folders are their fixed names here, which the provider can't know.
    public readonly List<Place> Places = [new("inbox", "Posteingang", null), new("sentitems", "Gesendete Elemente", null), new("drafts", "Entwürfe", null), new("deleteditems", "Gelöschte Elemente", null), new("junkemail", "Junk-E-Mail", null),
        new("archive", "Archiv", null), new("outbox", "Postausgang", null), new("search1", "Unread mail", null) { Type = "#microsoft.graph.mailSearchFolder" }];
    public readonly Dictionary<string, JsonObject> Rules = [];
    readonly List<(string Folder, Item Item, bool OnlyRead)> log = [];
    readonly List<Item[]> readings = [];
    /// <summary>How many folders a page of the folder list holds.</summary>
    public int FolderPage = 100;
    /// <summary>Whether a change of the read state alone is reported with nothing but the id and that state.</summary>
    public bool Terse = true;
    /// <summary>Whether the list of changes brings extended properties, and if not, whether asking for them is an error. The documentation leaves it open.</summary>
    public bool Expands = true, Strict;
    /// <summary>Reports the first item of each page a second time.</summary>
    public bool Repeats;
    /// <summary>Which answer the service gives about a link it has forgotten.</summary>
    public (int Status, string Code) Expiry = (410, "syncStateNotFound");

    void Note(Item item, string folder, bool onlyRead = false) => log.Add((folder, item, onlyRead));
    Place? Named(string id) => Places.FirstOrDefault(p => p.Id == id && p.Type == "");
    public Place Add(string name, string? parent = null) { lock (gate) { var place = new Place(NewId("D"), name, parent); Places.Add(place); return place; } }
    public void Expire(string folder) { lock (gate) Named(folder)!.Age++; }
    public void ExpireAll() { lock (gate) foreach (var p in Places) p.Age++; }
    /// <summary>Removes a folder with everything in it, as another program would.</summary>
    public void Drop(string folder)
    {
        lock (gate)
        {
            foreach (var child in Places.Where(p => p.Parent == folder).ToArray()) Drop(child.Id);
            Places.RemoveAll(p => p.Id == folder);
            Items.RemoveAll(i => i.Folder == folder);
        }
    }

    JsonObject Show(Place p)
    {
        var shown = new JsonObject
        {
            ["id"] = p.Id, ["displayName"] = p.Name, ["parentFolderId"] = p.Parent ?? "root", ["childFolderCount"] = Places.Count(c => c.Parent == p.Id), ["totalItemCount"] = p.Others + Items.Count(i => i.Folder == p.Id && Visible(i)),
            ["unreadItemCount"] = Items.Count(i => i.Folder == p.Id && Visible(i) && !i.Read)
        };
        if (p.Type.Length > 0) shown["@odata.type"] = p.Type;
        return shown;
    }

    Answer Folder(Asked a, string id, string rest, Dictionary<string, string> query, bool lasting)
    {
        if (id.Length == 0) return a.Method == "POST" ? NewFolder(a, null) : FolderList(null, query);
        if (id == Recoverable && rest == "/messages") return List(Items.Where(i => Hidden(i)), query, lasting);
        if (Named(id) is not { } place) return Refuse(404, "ErrorFolderNotFound");
        switch (a.Method, rest)
        {
            case ("GET", ""): return Ok(Show(place));
            case ("GET", "/childFolders"): return FolderList(id, query);
            case ("POST", "/childFolders"): return NewFolder(a, id);
            case ("GET", "/messages"): return List(Items.Where(i => i.Folder == id && Visible(i)), query, lasting);
            case ("GET", "/messages/delta"): return Changes(a, place, query, lasting);
            case ("PATCH", ""):
                if (Places.Any(p => p.Parent == place.Parent && p != place && p.Name.Equals((string)a.Body!["displayName"]!, StringComparison.OrdinalIgnoreCase))) return Refuse(409, "ErrorFolderExists");
                place.Name = (string)a.Body!["displayName"]!;
                return Ok(Show(place));
            case ("DELETE", ""): Drop(id); return new(204);
        }
        return Refuse(400, "BadRequest");
    }

    Answer NewFolder(Asked a, string? parent)
    {
        var name = (string)a.Body!["displayName"]!;
        return Places.Any(p => p.Parent == parent && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? Refuse(409, "ErrorFolderExists") : Ok(Show(Add(name, parent)), 201);
    }

    Answer FolderList(string? parent, Dictionary<string, string> query)
    {
        int skip = int.Parse(query.GetValueOrDefault("$skip") ?? "0", CultureInfo.InvariantCulture);
        var all = Places.Where(p => p.Parent == parent).ToArray();
        var page = new JsonObject { ["value"] = new JsonArray([.. all.Skip(skip).Take(FolderPage).Select(p => (JsonNode)Show(p))]) };
        if (all.Length > skip + FolderPage) page["@odata.nextLink"] = $"https://graph.microsoft.com/v1.0/me/mailFolders{(parent == null ? "" : $"/{Uri.EscapeDataString(parent)}/childFolders")}?$skip={skip + FolderPage}";
        return Ok(page);
    }

    Answer Rule(Asked a, string id)
    {
        if (a.Method == "GET") return Ok(new JsonObject { ["value"] = new JsonArray([.. Rules.Select(r => { var rule = (JsonObject)r.Value.DeepClone(); rule["id"] = r.Key; return (JsonNode)rule; })]) });
        if (!Rules.TryGetValue(id, out var known)) return Missing();
        foreach (var (name, value) in a.Body!.AsObject()) known[name] = value?.DeepClone();
        return Ok(known.DeepClone());
    }

    // Changes. A link holds the folder's age, the place in the log, and while a first reading goes on also where in the folder it stands.

    Answer Changes(Asked a, Place place, Dictionary<string, string> query, bool lasting)
    {
        if (Selected(query) is { } wrong) return wrong;
        int size = int.Parse(Regex.Match(a.Prefer, @"odata\.maxpagesize=(\d+)") is { Success: true } asked ? asked.Groups[1].Value : "10", CultureInfo.InvariantCulture);
        string token = query.GetValueOrDefault("$skiptoken") ?? query.GetValueOrDefault("$deltatoken") ?? "";
        if (token.Length == 0)
        {
            if (Strict && query.ContainsKey("$expand")) return Refuse(400, "ErrorInvalidUrlQuery");
            if (query.GetValueOrDefault("$orderby") is { } order && order != "receivedDateTime desc") return Refuse(400, "ErrorInvalidUrlQuery");
            // The service remembers what it is listing, so what leaves the folder meanwhile doesn't shift the rest.
            readings.Add([.. Items.Where(i => i.Folder == place.Id && Visible(i)).OrderByDescending(i => (string)i.Fields["receivedDateTime"]!, StringComparer.Ordinal)]);
            token = $"{place.Age}.{log.Count}.{readings.Count - 1}-0.{Packed("$select")}.{Packed("$expand")}";
            string Packed(string name) => Uri.EscapeDataString(query.GetValueOrDefault(name) ?? "").Replace(".", "%2E");
        }
        else if (query.Count > 1) return Refuse(400, "BadRequest");
        var parts = token.Split('.', 5);
        int age = int.Parse(parts[0]), since = int.Parse(parts[1]), reading = parts[2] == "d" ? -1 : int.Parse(parts[2].Split('-')[0]);
        if (age != place.Age) return Refuse(Expiry.Status, Expiry.Code);
        // What was asked for at the start is part of the link and goes on from page to page.
        var kept = new Dictionary<string, string> { ["$select"] = Uri.UnescapeDataString(parts[3]) };
        if (Expands && parts[4].Length > 0) kept["$expand"] = Uri.UnescapeDataString(parts[4]);
        var shown = new List<JsonNode>();
        string link;
        string Link(string kind, string where, int from) => $"https://graph.microsoft.com/v1.0/me/mailFolders/{Uri.EscapeDataString(place.Id)}/messages/delta?${kind}={Uri.EscapeDataString($"{place.Age}.{from}.{where}.{parts[3]}.{parts[4]}")}";
        if (reading >= 0)
        {
            // The first reading, newest first. Whatever changes meanwhile is reported afterwards.
            int at = int.Parse(parts[2].Split('-')[1]);
            foreach (var item in readings[reading].Skip(at).Take(size)) if (Items.Contains(item) && item.Folder == place.Id) shown.Add(Show(item, kept, lasting));
            link = at + size < readings[reading].Length ? Link("skiptoken", $"{reading}-{at + size}", since) : Link("deltatoken", "d", since);
        }
        else
        {
            var seen = new HashSet<Item>();
            int next = since;
            for (; next < log.Count && shown.Count < size; next++)
            {
                var (folder, item, _) = log[next];
                if (folder != place.Id || !seen.Add(item)) continue;
                // Something that hasn't shown up yet is reported when it does.
                if (Items.Contains(item) && !Visible(item)) continue;
                if (!Items.Contains(item) || item.Folder != place.Id) shown.Add(new JsonObject { ["id"] = lasting ? item.Lasting : item.Id, ["@removed"] = new JsonObject { ["reason"] = "deleted" } });
                else if (Terse && log.Skip(since).Where(l => l.Item == item && l.Folder == place.Id).All(l => l.OnlyRead)) shown.Add(new JsonObject { ["id"] = lasting ? item.Lasting : item.Id, ["isRead"] = item.Read });
                else shown.Add(Show(item, kept, lasting));
            }
            bool more = log.Skip(next).Any(l => l.Folder == place.Id);
            link = Link(more ? "skiptoken" : "deltatoken", "d", next);
        }
        if (Repeats && shown.Count > 0) shown.Add(shown[0].DeepClone());
        return Ok(new JsonObject { ["value"] = new JsonArray([.. shown]), [link.Contains("$skiptoken") ? "@odata.nextLink" : "@odata.deltaLink"] = link });
    }
}
