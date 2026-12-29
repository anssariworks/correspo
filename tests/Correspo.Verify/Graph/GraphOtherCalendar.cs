using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Correspo.Verify;

/// <summary>The calendar of the stand-in. It works series out by itself, on the clock of their own zone, and writes down everything it would have sent to people.</summary>
sealed partial class FakeGraphOther
{
    /// <summary>Events and series by id. Occurrences are worked out, unless they were changed.</summary>
    public readonly Dictionary<string, JsonObject> Events = [];
    readonly Dictionary<string, Dictionary<DateTime, JsonObject?>> changed = [];
    /// <summary>"invite bob@cove.example", "update …", "cancel …", "accept: comment", in order.</summary>
    public readonly List<string> Mails = [];
    /// <summary>Gives all-day events as moments in UTC instead of plain dates.</summary>
    public bool MoveAllDay;
    /// <summary>New events can't be found by a search yet.</summary>
    public bool Behind;
    public Dictionary<string, JsonObject> Schedules = new(StringComparer.OrdinalIgnoreCase);
    public int PageSize = 100;
    /// <summary>Files by event. What a person was sent carries those that were there at that moment.</summary>
    public readonly Dictionary<string, List<JsonObject>> Files = [];
    public readonly Dictionary<string, string> Carried = [];
    readonly Dictionary<string, (string Event, JsonObject Item, MemoryStream Bytes)> uploads = [];
    /// <summary>The largest piece an upload was given, and whether its pieces came in order and without a sign-in.</summary>
    public int LargestPiece; public bool UploadsClean = true;
    int answers, states;

    static DateTime Wall(JsonNode time) => DateTime.Parse(time["dateTime"]!.GetValue<string>(), CultureInfo.InvariantCulture);
    static TimeZoneInfo ZoneOf(JsonNode time) => TimeZoneInfo.FindSystemTimeZoneById(time["timeZone"]!.GetValue<string>());
    static DateTime Moment(DateTime wall, TimeZoneInfo zone) => TimeZoneInfo.ConvertTimeToUtc(zone.IsInvalidTime(wall) ? wall.AddHours(1) : wall, zone);
    static bool Is(JsonObject e, string name) => e[name]?.GetValue<bool>() == true;
    static string Said(JsonObject e, string name) => e[name]?.GetValue<string>() ?? "";
    public static string Uid(int n) => $"040000008200E00074C5B7101A82E00800000000{n:X8}ABCDEF";

    /// <summary>Puts an event there as if it had been made elsewhere.</summary>
    public string Put(JsonObject e)
    {
        var id = NewId("e"); e["id"] = id; e["iCalUId"] ??= Uid(last); e["isOrganizer"] ??= true; e["type"] = e["recurrence"] is JsonObject ? "seriesMaster" : "singleInstance";
        e["organizer"] ??= new JsonObject { ["emailAddress"] = new JsonObject { ["name"] = "Ann Reed", ["address"] = OtherLab.Self } };
        e["responseStatus"] ??= new JsonObject { ["response"] = Is(e, "isOrganizer") ? "organizer" : "notResponded", ["time"] = "0001-01-01T00:00:00Z" };
        Events[id] = e;
        return id;
    }
    static IEnumerable<string> Guests(JsonObject? e) => (e?["attendees"] as JsonArray ?? []).Select(a => a!["emailAddress"]!["address"]!.GetValue<string>());
    void Tell(string what, IEnumerable<string> people, string id = "") { foreach (var p in people) { Mails.Add(what + " " + p); if (what is "invite" or "update") Carried[p] = string.Join(", ", Files.GetValueOrDefault(id.Split('#')[0], []).Select(f => Said(f, "name"))); } }

    IEnumerable<DateTime> Starts(JsonObject e)
    {
        var pattern = e["recurrence"]!["pattern"]!; var range = e["recurrence"]!["range"]!; var first = Wall(e["start"]!); int every = pattern["interval"]!.GetValue<int>(), made = 0;
        var days = (pattern["daysOfWeek"] as JsonArray ?? []).Select(d => Enum.Parse<DayOfWeek>(d!.GetValue<string>(), true)).ToHashSet(); var type = pattern["type"]!.GetValue<string>();
        var begin = Enum.Parse<DayOfWeek>(pattern["firstDayOfWeek"]?.GetValue<string>() ?? "sunday", true); int place = Array.IndexOf(["first", "second", "third", "fourth", "last"], pattern["index"]?.GetValue<string>() ?? "first");
        static DateTime Week(DateTime d, DayOfWeek start) => d.Date.AddDays(-(((int)d.DayOfWeek - (int)start + 7) % 7));
        var end = range["type"]!.GetValue<string>() == "endDate" ? DateTime.Parse(range["endDate"]!.GetValue<string>(), CultureInfo.InvariantCulture) : first.Date.AddYears(6);
        for (var day = first.Date; day <= end; day = day.AddDays(1))
        {
            int length = DateTime.DaysInMonth(day.Year, day.Month), months = (day.Year - first.Year) * 12 + day.Month - first.Month;
            bool Placed() { var all = Enumerable.Range(1, length).Where(d => days.Contains(new DateTime(day.Year, day.Month, d).DayOfWeek)).ToList(); return all[place == 4 ? ^1 : place] == day.Day; }
            bool Dated() => day.Day == Math.Min(pattern["dayOfMonth"]!.GetValue<int>(), length);
            bool Month() => day.Month == pattern["month"]!.GetValue<int>() && (day.Year - first.Year) % every == 0;
            bool on = type switch
            {
                "daily" => (day - first.Date).Days % every == 0, "weekly" => days.Contains(day.DayOfWeek) && (Week(day, begin) - Week(first, begin)).Days / 7 % every == 0,
                "absoluteMonthly" => months % every == 0 && Dated(), "relativeMonthly" => months % every == 0 && Placed(), "absoluteYearly" => Month() && Dated(), "relativeYearly" => Month() && Placed(), _ => throw new InvalidOperationException(type)
            };
            if (!on) continue;
            if (range["type"]!.GetValue<string>() == "numbered" && ++made > range["numberOfOccurrences"]!.GetValue<int>()) yield break;
            yield return day + first.TimeOfDay;
        }
    }

    /// <summary>One occurrence on its own. Null when it was cancelled or never existed.</summary>
    JsonObject? Occurrence(JsonObject master, DateTime start)
    {
        if (changed.GetValueOrDefault(Said(master, "id")) is { } all && all.TryGetValue(start, out var own)) return own;
        var e = master.DeepClone().AsObject(); var zone = ZoneOf(e["start"]!); var length = Wall(e["end"]!) - Wall(e["start"]!);
        e["id"] = $"{Said(master, "id")}#{start:yyyyMMdd}"; e["seriesMasterId"] = Said(master, "id"); e["type"] = "occurrence"; e["recurrence"] = null; e["originalStart"] = Written(start, zone, Is(e, "isAllDay"));
        var uid = Said(master, "iCalUId"); if (uid.StartsWith("04000000")) e["iCalUId"] = $"{uid[..32]}{start.Year:X4}{start.Month:X2}{start.Day:X2}{uid[40..]}"; else e["iCalUId"] = $"{uid}/{start:yyyyMMdd}";
        e["start"]!["dateTime"] = start.ToString("s"); e["end"]!["dateTime"] = (start + length).ToString("s");
        return e;
    }
    string Written(DateTime wall, TimeZoneInfo zone, bool allDay) => (allDay && !MoveAllDay ? wall : Moment(wall, zone)).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    IEnumerable<JsonObject> Occurrences(JsonObject master) => Starts(master).Select(s => Occurrence(master, s)).OfType<JsonObject>();
    JsonObject? Find(string id)
    {
        if (id.Split('#') is not [var master, var day]) return Events.GetValueOrDefault(id);
        return Events.TryGetValue(master, out var m) && Starts(m).FirstOrDefault(s => s.ToString("yyyyMMdd") == day) is var start && start != default ? Occurrence(m, start) : null;
    }
    static bool Overlaps(JsonObject e, DateTime from, DateTime to) => Moment(Wall(e["start"]!), ZoneOf(e["start"]!)) < to && Moment(Wall(e["end"]!), ZoneOf(e["end"]!)) > from;

    /// <summary>The event as the service gives it out: times in UTC, the zone it was made in beside them, and kept properties only when asked for.</summary>
    JsonObject Shown(JsonObject stored, Asked a)
    {
        if (a.Prefer != "outlook.timezone=\"UTC\"") throw new InvalidOperationException("The time zone of the answer was left to chance.");
        var e = stored.DeepClone().AsObject(); bool allDay = Is(e, "isAllDay"); e["originalStartTimeZone"] ??= stored["start"]!["timeZone"]!.DeepClone();
        foreach (var name in new[] { "start", "end" }) e[name] = new JsonObject { ["dateTime"] = Written(Wall(stored[name]!), ZoneOf(stored[name]!), allDay).TrimEnd('Z') + ".0000000", ["timeZone"] = "UTC" };
        if (e["singleValueExtendedProperties"] is JsonArray kept) e["singleValueExtendedProperties"] = new JsonArray([.. kept.Where(p => a.Query.Contains($"$expand=singleValueExtendedProperties($filter=") && a.Query.Contains($"id eq '{p!["id"]}'")).Select(p => p!.DeepClone())]);
        return e;
    }
    HttpResponseMessage Paged(IEnumerable<JsonObject> all, Asked a, Dictionary<string, string> query)
    {
        int skip = int.Parse(query.GetValueOrDefault("$skip", "0"), CultureInfo.InvariantCulture); var list = all.ToList();
        var page = Page(list.Skip(skip).Take(PageSize).Select(e => Shown(e, a)));
        if (list.Count > skip + PageSize) page["@odata.nextLink"] = "https://graph.microsoft.com/v1.0/" + a.Path.Replace("=", "%3D").Replace("+", "%2B").Replace("me/events/eAAMk/", "me/events/eAAMk%2F") + "?" + string.Join('&', query.Where(q => q.Key != "$skip").Select(q => q.Key + "=" + Uri.EscapeDataString(q.Value))) + "&$skip=" + (skip + PageSize);
        return Json(page);
    }

    HttpResponseMessage? Calendar(Asked a, Dictionary<string, string> query)
    {
        if (a.Path == "me/calendar/getSchedule")
            return Json(new JsonObject { ["value"] = new JsonArray([.. a.Body!["schedules"]!.AsArray().Select(s => s!.GetValue<string>()).Select(s => (JsonNode)(Schedules.TryGetValue(s, out var found) ? Free(found, a.Body) : new JsonObject { ["scheduleId"] = s, ["error"] = new JsonObject { ["message"] = "Unknown", ["responseCode"] = "ErrorMailRecipientNotFound" } }))]) });
        (DateTime, DateTime) Window() => (DateTime.Parse(query["startDateTime"], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal), DateTime.Parse(query["endDateTime"], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal));
        if (a.Path == "me/calendarView")
        {
            var (from, to) = Window();
            return Paged(Events.Values.SelectMany(e => e["recurrence"] is JsonObject ? Occurrences(e) : [e]).Where(e => Overlaps(e, from, to)), a, query);
        }
        if (a.Path == "me/events" && a.Method == "GET")
        {
            var filter = query["$filter"];
            if (Regex.Match(filter, "^iCalUId eq '(.+)'$") is { Success: true } uid) return Paged(Events.Values.Where(e => Said(e, "iCalUId") == uid.Groups[1].Value.Replace("''", "'")), a, query);
            var ours = Regex.Match(filter, @"^singleValueExtendedProperties/Any\(ep: ep/id eq '(.+)' and ep/value eq '(.+)'\)$");
            if (!ours.Success) return Problem(HttpStatusCode.BadRequest, "ErrorInvalidUrlQueryFilter", "The query filter contains one or more invalid nodes.");
            return Paged(Events.Values.Where(e => !Behind && (e["singleValueExtendedProperties"] as JsonArray ?? []).Any(p => Said(p!.AsObject(), "id") == ours.Groups[1].Value && Said(p!.AsObject(), "value") == ours.Groups[2].Value.Replace("''", "'"))), a, query);
        }
        if (a.Path == "me/events")
        {
            if (Events.Values.FirstOrDefault(e => Said(e, "transactionId") == Said(a.Body!, "transactionId")) is { } twin) return Json(Shown(twin, a), HttpStatusCode.Created);
            var e = a.Body!.DeepClone().AsObject(); var made = Put(e); Store(e); Tell("invite", Guests(e), made);
            return Json(Shown(e, a), HttpStatusCode.Created);
        }
        if (!a.Path.StartsWith("me/events/")) return null;
        if (Regex.Match(a.Path, "^me/events/(.+?)/attachments(?:/(.+?))?(/\\$value)?$") is { Success: true } files) return File(a, files.Groups[1].Value, files.Groups[2].Value, files.Groups[3].Success);
        var parts = Regex.Match(a.Path["me/events/".Length..], "^(.+?)(?:/(instances|cancel|accept|tentativelyAccept|decline|forward))?$");
        string id = parts.Groups[1].Value, action = parts.Groups[2].Value;
        if (Find(id) is not { } found) return Missing();
        switch (a.Method, action)
        {
            case ("GET", "instances"): var (from, to) = Window(); return Paged(Occurrences(found).Where(e => Overlaps(e, from, to)), a, query);
            case ("GET", _):
                var shown = Shown(found, a);
                // Named by hand, and only for the series itself.
                if (Events.ContainsKey(id) && found["recurrence"] is JsonObject && changed.GetValueOrDefault(id) is var apart)
                {
                    if (query.GetValueOrDefault("$select", "").Contains("cancelledOccurrences")) shown["cancelledOccurrences"] = new JsonArray([.. (apart ?? []).Where(d => d.Value == null).Select(d => (JsonNode)$"OID.{id}.{d.Key:yyyy-MM-dd}")]);
                    if (query.GetValueOrDefault("$expand", "").Contains("exceptionOccurrences")) shown["exceptionOccurrences"] = new JsonArray([.. (apart ?? []).Where(d => d.Value != null).Select(d => (JsonNode)new JsonObject { ["id"] = d.Value!["id"]!.GetValue<string>() })]);
                }
                return Json(shown);
            case ("DELETE", _): if (Is(found, "isOrganizer")) Tell("cancel", Guests(found)); Remove(id); return None(HttpStatusCode.NoContent);
            case ("PATCH", _): return Json(Shown(Change(id, found, a.Body!), a));
            case (_, "cancel"):
                if (!Is(found, "isOrganizer")) return Problem(HttpStatusCode.BadRequest, "ErrorInvalidRequest", "Your request can't be completed. You need to be an organizer to cancel a meeting.");
                Tell("cancel", Guests(found)); if (Said(a.Body!, "comment") is { Length: > 0 } why) Mails.Add("comment: " + why); Remove(id); return None(HttpStatusCode.Accepted);
            case (_, "forward"):
                var more = a.Body!["ToRecipients"]!.AsArray().Select(p => p!["emailAddress"]!["address"]!.GetValue<string>()).ToList(); Tell("invite", more, id); if (Said(a.Body!, "Comment") is { Length: > 0 } note) Mails.Add("comment: " + note);
                if (!Is(found, "isOrganizer")) Mails.Add("tell organiser"); return None(HttpStatusCode.Accepted);
            default:
                if (action == "accept" && a.Body!.ContainsKey("proposedNewTime")) return Problem(HttpStatusCode.BadRequest, "BadRequest", "accept has no such parameter.");
                if (Is(a.Body!, "sendResponse")) Mails.Add($"{action}: {Said(a.Body!, "comment")}{(a.Body!["proposedNewTime"] is { } p ? $"{Wall(p["start"]!):s} {p["start"]!["timeZone"]}" : "")}");
                if (action == "decline") { Remove(id); return None(HttpStatusCode.Accepted); }
                var answered = Own(id, found); answered["responseStatus"] = new JsonObject { ["response"] = action == "accept" ? "accepted" : "tentativelyAccepted", ["time"] = $"2026-03-02T08:00:{++answers:00}Z" }; answered["showAs"] = action == "accept" ? "oof" : "tentative";
                return None(HttpStatusCode.Accepted);
        }
    }
    /// <summary>Files on an event. Putting one there tells nobody. A large one is announced first and then sent in pieces to an address of its own.</summary>
    HttpResponseMessage File(Asked a, string id, string file, bool content)
    {
        id = id.Split('#')[0]; if (!Events.TryGetValue(id, out var e)) return Missing(); if (!Files.TryGetValue(id, out var all)) Files[id] = all = [];
        if (file == "createUploadSession") { var ticket = NewId("up").Replace("/", ""); uploads[ticket] = (id, a.Body!["AttachmentItem"]!.DeepClone().AsObject(), new()); return Json(new JsonObject { ["uploadUrl"] = "https://upload.example/" + Uri.EscapeDataString(ticket) }, HttpStatusCode.Created); }
        static JsonObject Listed(JsonObject f) { var shown = f.DeepClone().AsObject(); shown.Remove("contentBytes"); return shown; }
        if (a.Method == "GET" && file.Length == 0) return Json(new JsonObject { ["value"] = new JsonArray([.. all.Select(Listed)]) });
        if (a.Method == "POST") return Convert.FromBase64String(Said(a.Body!, "contentBytes")) is { Length: < 3 << 20 } bytes ? Json(Listed(Attach(id, Said(a.Body!, "name"), Said(a.Body!, "contentType"), bytes)), HttpStatusCode.Created) : Problem(HttpStatusCode.RequestEntityTooLarge, "ErrorMessageSizeExceeded", "Too large.");
        if (all.FirstOrDefault(f => Said(f, "id") == file) is not { } one) return Missing();
        if (a.Method == "DELETE") { all.Remove(one); e["hasAttachments"] = all.Count > 0; e["changeKey"] = "k" + ++states; return None(HttpStatusCode.NoContent); }
        return content ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(Convert.FromBase64String(Said(one, "contentBytes"))) } : Json(Listed(one));
    }
    JsonObject Attach(string id, string name, string type, byte[] bytes)
    {
        var f = new JsonObject { ["@odata.type"] = "#microsoft.graph.fileAttachment", ["id"] = NewId("a"), ["name"] = name, ["contentType"] = type, ["size"] = bytes.Length + 180, ["isInline"] = false, ["contentBytes"] = Convert.ToBase64String(bytes) };
        Files[id].Add(f); Events[id]["hasAttachments"] = true; Events[id]["changeKey"] = "k" + ++states;
        return f;
    }
    /// <summary>One piece of a large file. It has to follow the one before, and the last one makes the file.</summary>
    HttpResponseMessage Piece(string ticket, long from, long whole, byte[] piece, bool signed)
    {
        if (!uploads.TryGetValue(ticket, out var up)) return Missing();
        UploadsClean &= !signed && from == up.Bytes.Length && (piece.Length % (320 << 10) == 0 || from + piece.Length == whole); LargestPiece = Math.Max(LargestPiece, piece.Length);
        up.Bytes.Write(piece); if (up.Bytes.Length < whole) return Json(new JsonObject());
        Attach(up.Event, Said(up.Item, "name"), Said(up.Item, "contentType"), up.Bytes.ToArray()); uploads.Remove(ticket);
        return None(HttpStatusCode.Created);
    }
    static JsonNode Free(JsonObject schedule, JsonObject question)
    {
        DateTime from = Wall(question["startTime"]!), to = Wall(question["endTime"]!); var e = schedule.DeepClone().AsObject();
        if (e["scheduleItems"] is JsonArray items) e["scheduleItems"] = new JsonArray([.. items.Where(i => Wall(i!["start"]!) < to && Wall(i["end"]!) > from).Select(i => i!.DeepClone())]);
        return e;
    }

    /// <summary>What the service does with an event it is given: it writes descriptions its own way and makes the online meeting.</summary>
    static void Store(JsonObject e)
    {
        if (e["body"] is JsonObject body && Said(body, "content") is { Length: > 0 } html && !html.StartsWith("<html>")) body["content"] = $"<html><head>\r\n<meta charset=\"utf-8\">\r\n</head>\r\n<body>\r\n{html}\r\n{(Is(e, "isOnlineMeeting") ? "<div>Join: <a href=\"https://teams.example/join/1\">https://teams.example/join/1</a></div>" : "")}</body></html>";
        if (Is(e, "isOnlineMeeting") && e["onlineMeeting"] == null) e["onlineMeeting"] = new JsonObject { ["joinUrl"] = "https://teams.example/join/1" };
    }
    JsonObject Own(string id, JsonObject found)
    {
        if (Events.ContainsKey(id)) return found;
        var master = Said(found, "seriesMasterId"); if (!changed.TryGetValue(master, out var all)) changed[master] = all = [];
        found["type"] = "exception"; all[Starts(Events[master]).First(s => s.ToString("yyyyMMdd") == id.Split('#')[1])] = found;
        return found;
    }
    void Remove(string id)
    {
        if (Events.Remove(id)) return;
        Own(id, Find(id)!); var all = changed[id.Split('#')[0]]; all[all.Keys.First(k => k.ToString("yyyyMMdd") == id.Split('#')[1])] = null;
    }
    JsonObject Change(string id, JsonObject found, JsonObject changes)
    {
        var e = Own(id, found); var before = Guests(e).ToList();
        foreach (var (name, value) in changes)
            if (name == "singleValueExtendedProperties")
            {
                var kept = e[name] as JsonArray ?? []; var names = value!.AsArray().Select(p => Said(p!.AsObject(), "id")).ToList();
                e[name] = new JsonArray([.. kept.Where(p => !names.Contains(Said(p!.AsObject(), "id"))).Concat(value.AsArray()).Select(p => p!.DeepClone())]);
            }
            else
            {
                var old = e[name] as JsonArray; e[name] = value?.DeepClone(); if (name != "attendees") continue;
                // Whoever stays in the list keeps the answer they gave.
                foreach (var a in e[name]!.AsArray().Select(a => a!.AsObject())) if (a["status"] == null && old?.FirstOrDefault(o => Of(o!) == Of(a))?["status"] is { } given) a["status"] = given.DeepClone();
                static string Of(JsonNode a) => a["emailAddress"]!["address"]!.GetValue<string>().ToLowerInvariant();
            }
        if (changes.ContainsKey("start")) { e["originalStartTimeZone"] = null; e.Remove("originalStartTimeZone"); if (Events.ContainsKey(id)) changed.Remove(id); }
        if (Events.ContainsKey(id)) e["type"] = e["recurrence"] is JsonObject ? "seriesMaster" : "singleInstance";
        Store(e); e["changeKey"] = "k" + ++states;
        var after = Guests(e).ToList(); var names2 = changes.Select(c => c.Key).ToHashSet();
        if (names2.SetEquals(["attendees"])) { var kept = Files.GetValueOrDefault(id); Files.Remove(id); Tell("invite", after.Except(before), id); Tell("cancel", before.Except(after)); if (kept != null) Files[id] = kept; }
        else if (!names2.IsSubsetOf(["showAs", "isReminderOn", "reminderMinutesBeforeStart", "sensitivity", "categories"])) { Tell("invite", after.Except(before), id); Tell("update", after.Intersect(before), id); Tell("cancel", before.Except(after)); }
        return e;
    }
}
