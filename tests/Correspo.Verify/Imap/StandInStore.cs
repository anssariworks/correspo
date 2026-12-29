using System.Text;
using MimeKit;

namespace Correspo.Verify.ImapFakes;

/// <summary>What the pretend mail service is like. The defaults are a modern ordinary server.</summary>
sealed record Traits
{
    public bool Gmail { get; init; }
    public bool CondStore { get; init; } = true;
    public bool Move { get; init; } = true;
    public bool UidPlus { get; init; } = true;
    public bool Idle { get; init; } = true;
    public bool ESearch { get; init; } = true;
    public bool ListStatus { get; init; } = true;
    public bool Keywords { get; init; } = true;
    public bool SpecialUse { get; init; } = true;
    public bool TokensOnly { get; init; }
    public bool Utf8Mail { get; init; } = true;
    public int SizeLimit { get; init; } = 25_000_000;
    public string Trash { get; init; } = "Trash";
    /// <summary>What an ordinary server calls Drafts, Sent, Junk and Archive.</summary>
    public string[] Names { get; init; } = ["Drafts", "Sent", "Junk", "Archive"];
    /// <summary>Names of Gmail's own folders in another language.</summary>
    public string AllMail { get; init; } = "All Mail";
    public string Hidden { get; init; } = "";
    /// <summary>Some servers keep every folder below INBOX.</summary>
    public string Prefix { get; init; } = "";
    /// <summary>Gmail's copy of a sent message shows up only when a check says so.</summary>
    public bool LateSentCopy { get; init; }
}

/// <summary>One message. On Gmail it stands in several folders at once and its flags are shared, elsewhere every copy is its own.</summary>
sealed class Letter
{
    public required byte[] Bytes { get; init; }
    public required ulong Id { get; init; }
    public ulong Thread { get; init; }
    public DateTimeOffset Arrived { get; init; }
    public HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Labels { get; } = new(StringComparer.Ordinal);
    MimeMessage? mime;
    public MimeMessage Mime => mime ??= MimeMessage.Load(new MemoryStream(Bytes));
    public string MessageId => Mime.MessageId ?? "";
}

sealed class Slot { public required uint Uid { get; init; } public required Letter Letter { get; init; } public ulong Mod { get; set; } }

sealed class Box
{
    public required string Name { get; set; }
    public string Use { get; init; } = "";
    public bool Holds { get; init; } = true;
    public uint Validity { get; set; } = 1000;
    public uint Next { get; set; } = 1;
    public ulong Mod { get; set; } = 1;
    public List<Slot> Slots { get; } = [];
}

/// <summary>The mail behind the stand-in. Every change bumps the counters a real server would bump, and wakes the sessions that are listening.</summary>
sealed class StandInStore
{
    readonly Traits traits;
    ulong mod = 10, ids = 1_700_000_000_000_000_000;
    public readonly Lock Gate = new();
    public List<Box> Boxes { get; } = [];
    public event Action? Touched;
    public List<Letter> Withheld { get; } = [];
    /// <summary>Everything that ceased to exist for good, whoever asked for it.</summary>
    public List<Letter> Destroyed { get; } = [];
    /// <summary>Messages whose structure the server refuses to describe, and ones it describes with nonsense.</summary>
    public HashSet<Letter> Spoiled { get; } = [];
    public HashSet<Letter> Garbled { get; } = [];
    /// <summary>Folders that a list leaves out although they are there.</summary>
    public HashSet<string> Unlisted { get; } = [];
    bool silent;
    /// <summary>A change that no change number tells of.</summary>
    public void Silently(Action change) { silent = true; try { change(); } finally { silent = false; } }

    public StandInStore(Traits traits)
    {
        this.traits = traits;
        Boxes.Add(new() { Name = "INBOX" });
        if (traits.Gmail)
        {
            Boxes.Add(new() { Name = "[Gmail]", Holds = false });
            foreach (var (name, use) in new[] { (traits.AllMail, "\\All"), ("Drafts", "\\Drafts"), ("Important", "\\Important"), ("Sent Mail", "\\Sent"), ("Spam", "\\Junk"), ("Starred", "\\Flagged"), (traits.Trash, "\\Trash") })
                if (traits.Hidden != use) Boxes.Add(new() { Name = "[Gmail]/" + name, Use = use });
        }
        else
            foreach (var (name, use) in new[] { (traits.Names[0], "\\Drafts"), (traits.Names[1], "\\Sent"), (traits.Trash, "\\Trash"), (traits.Names[2], "\\Junk"), (traits.Names[3], "\\Archive") })
                Boxes.Add(new() { Name = traits.Prefix + name, Use = use });
    }

    public Box Box(string name) => Find(name) ?? throw new InvalidOperationException("No folder " + name);
    public Box? Find(string name) => Boxes.FirstOrDefault(b => b.Name == name || b.Name == "INBOX" && name.Equals("INBOX", StringComparison.OrdinalIgnoreCase));
    public Box Used(string use) => Boxes.First(b => b.Use == use);

    void Tell() => Touched?.Invoke();
    public ulong NextId() => ids += 7919;

    /// <summary>A message arrives. Labels, divided by |, are only meant for Gmail, where the folder follows from them.</summary>
    public Letter Deliver(string box, byte[] bytes, DateTimeOffset arrived, string flags = "", string labels = "", ulong thread = 0)
    {
        lock (Gate)
        {
            var letter = new Letter { Bytes = bytes, Id = NextId(), Arrived = arrived, Thread = thread == 0 ? ids : thread };
            foreach (var flag in flags.Split(' ', StringSplitOptions.RemoveEmptyEntries)) letter.Flags.Add(flag);
            if (traits.Gmail) Label(letter, labels.Split('|', StringSplitOptions.RemoveEmptyEntries));
            else Put(letter, Box(box));
            Tell();
            return letter;
        }
    }

    public Slot Put(Letter letter, Box box)
    {
        var slot = new Slot { Uid = box.Next++, Letter = letter, Mod = box.Mod = ++mod };
        box.Slots.Add(slot);
        return slot;
    }
    void Take(Letter letter, Box box) { if (box.Slots.RemoveAll(s => s.Letter == letter) > 0) box.Mod = ++mod; }
    public IEnumerable<Box> Where(Letter letter) => Boxes.Where(b => b.Slots.Any(s => s.Letter == letter));
    /// <summary>The folder on an ordinary server, and the ones that matter on Gmail, for checks to compare.</summary>
    public string Place(Letter letter) { lock (Gate) return string.Join(",", Where(letter).Select(b => b.Name.Replace("[Gmail]/", ""))); }
    public Letter? ByMessageId(string id) { lock (Gate) return Boxes.SelectMany(b => b.Slots).Select(s => s.Letter).FirstOrDefault(l => l.MessageId == id); }
    public int Count(string box) { lock (Gate) return Box(box).Slots.Count; }

    /// <summary>Puts a Gmail message into exactly the folders its labels stand for.</summary>
    public void Label(Letter letter, IEnumerable<string> labels)
    {
        var next = labels.ToHashSet(StringComparer.Ordinal);
        bool same = letter.Labels.SetEquals(next);
        letter.Labels.Clear(); letter.Labels.UnionWith(next);
        var hidden = Where(letter).FirstOrDefault(b => b.Use is "\\Trash" or "\\Junk");
        foreach (var box in Boxes.Where(b => b.Holds && b.Use is not ("\\Trash" or "\\Junk")))
        {
            bool belongs = hidden == null && (box.Use == "\\All" || (box.Name == "INBOX" ? next.Contains("\\Inbox") : next.Contains(box.Use.Length > 0 ? box.Use == "\\Flagged" ? "\\Starred" : box.Use == "\\Drafts" ? "\\Draft" : box.Use : box.Name)));
            bool there = box.Slots.Any(s => s.Letter == letter);
            if (belongs && !there) Put(letter, box);
            if (!belongs && there) Take(letter, box);
        }
        if (!same) Bump(letter);
    }

    /// <summary>A label is renamed or deleted. The messages that carry it aren't counted as changed, which is the worst a server could do.</summary>
    public void Relabel(string from, string? to)
    {
        lock (Gate)
        {
            var box = Box(from);
            foreach (var letter in Boxes.SelectMany(b => b.Slots).Select(s => s.Letter).Distinct()) if (letter.Labels.Remove(from) && to != null) letter.Labels.Add(to);
            if (to == null) Boxes.Remove(box); else box.Name = to;
        }
    }

    public void Bump(Letter letter)
    {
        if (silent) return;
        ulong now = ++mod;
        foreach (var box in Boxes) foreach (var slot in box.Slots.Where(s => s.Letter == letter)) (slot.Mod, box.Mod) = (now, now);
    }

    public void Flag(Letter letter, string flag, bool on)
    {
        lock (Gate)
        {
            if (on ? letter.Flags.Add(flag) : letter.Flags.Remove(flag)) Bump(letter);
            Tell();
        }
    }

    /// <summary>Another program moves or files a message.</summary>
    public Slot? Move(Letter letter, Box from, Box to)
    {
        lock (Gate)
        {
            Slot? moved;
            if (traits.Gmail) moved = MoveGmail(letter, from, to);
            else { Take(letter, from); moved = Put(letter, to); }
            Tell();
            return moved;
        }
    }

    Slot? MoveGmail(Letter letter, Box from, Box to)
    {
        if (to.Use is "\\Trash" or "\\Junk")
        {
            foreach (var box in Where(letter).ToArray()) Take(letter, box);
            letter.Labels.Remove("\\Inbox");
            return Put(letter, to);
        }
        if (from.Use is "\\Trash" or "\\Junk") Take(letter, from);
        var labels = letter.Labels.ToHashSet(StringComparer.Ordinal);
        if (from.Name == "INBOX") labels.Remove("\\Inbox");
        else if (from.Use.Length == 0) labels.Remove(from.Name);
        if (to.Name == "INBOX") labels.Add("\\Inbox");
        else if (to.Use.Length == 0) labels.Add(to.Name);
        Label(letter, labels);
        return to.Slots.FirstOrDefault(s => s.Letter == letter);
    }

    public Slot? Copy(Letter letter, Box to)
    {
        lock (Gate)
        {
            Slot? copy;
            if (!traits.Gmail)
            {
                var twin = new Letter { Bytes = letter.Bytes, Id = NextId(), Thread = letter.Thread, Arrived = letter.Arrived };
                twin.Flags.UnionWith(letter.Flags);
                copy = Put(twin, to);
            }
            else if (to.Use is "\\Trash" or "\\Junk") copy = MoveGmail(letter, to, to);
            else { Label(letter, letter.Labels.Append(to.Name == "INBOX" ? "\\Inbox" : to.Name)); copy = to.Slots.FirstOrDefault(s => s.Letter == letter); }
            Tell();
            return copy;
        }
    }

    /// <summary>Gmail at its most dangerous setting: expunging from any folder outside Trash and Spam deletes the message for good, and there it always does.</summary>
    public void Expunge(Box box, Func<Slot, bool> which)
    {
        lock (Gate)
        {
            foreach (var slot in box.Slots.Where(s => s.Letter.Flags.Contains("\\Deleted") && which(s)).ToArray())
            {
                if (traits.Gmail) foreach (var other in Where(slot.Letter).ToArray()) Take(slot.Letter, other);
                else Take(slot.Letter, box);
                Destroyed.Add(slot.Letter);
            }
            Tell();
        }
    }

    /// <summary>Another program deletes a message for good.</summary>
    public void Remove(Letter letter)
    {
        lock (Gate) { foreach (var box in Where(letter).ToArray()) Take(letter, box); Tell(); }
    }

    /// <summary>The server gives every message in a folder a new number, as after a restored backup.</summary>
    public void Renumber(string name)
    {
        lock (Gate)
        {
            var box = Box(name);
            var letters = box.Slots.Select(s => s.Letter).ToArray();
            box.Slots.Clear(); box.Validity++; box.Next = 1;
            foreach (var letter in letters) Put(letter, box);
            Tell();
        }
    }

    public Box Create(string name, string use = "")
    {
        lock (Gate)
        {
            var box = new Box { Name = name, Use = use, Validity = (uint)(2000 + Boxes.Count) };
            Boxes.Add(box);
            return box;
        }
    }

    /// <summary>What a mail program sent. Gmail files it by itself.</summary>
    public void Sent(byte[] data, DateTimeOffset now)
    {
        if (!traits.Gmail) return;
        if (traits.LateSentCopy) lock (Gate) { Withheld.Add(new() { Bytes = data, Id = NextId(), Arrived = now }); return; }
        Deliver("", data, now, "\\Seen", "\\Sent");
    }
    public void ReleaseSent()
    {
        Letter[] waiting;
        lock (Gate) { waiting = [.. Withheld]; Withheld.Clear(); }
        foreach (var letter in waiting) Deliver("", letter.Bytes, letter.Arrived, "\\Seen", "\\Sent");
    }

    public static byte[] Mail(string from, string to, string subject, string body = "Hello.", string? id = null, string extra = "", DateTimeOffset? date = null) => Encoding.UTF8.GetBytes(
        $"From: {from}\r\nTo: {to}\r\nSubject: {subject}\r\nDate: {(date ?? new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero)).ToString("r").Replace("GMT", "+0000")}\r\nMessage-ID: <{id ?? Guid.NewGuid().ToString("N") + "@cove.example"}>\r\n{extra}"
        + (extra.Contains("Content-Type", StringComparison.Ordinal) ? "" : "MIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\n") + "\r\n" + body + "\r\n");
}
