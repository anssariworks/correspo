using System.Globalization;
using System.Text;

namespace Correspo.Verify.ImapFakes;

/// <summary>One IMAP session. It keeps its own numbering of the open folder, as the protocol asks, and tells what changed before each answer ends.</summary>
sealed class StandInImap(StandIn server, Wire wire)
{
    readonly StandInStore mail = server.Mail;
    readonly Traits traits = server.Traits;
    Box? box;
    bool writable, signedIn, condstore;
    uint validity;
    /// <summary>The open folder as this session knows it: position is the number, and the counter tells which flags are news.</summary>
    readonly List<(Slot Slot, ulong Mod)> view = [];

    string Abilities => "IMAP4rev1 UNSELECT NAMESPACE ID ENABLE LITERAL+ CHILDREN" + (traits.Idle ? " IDLE" : "") + (traits.UidPlus ? " UIDPLUS" : "") + (traits.Move ? " MOVE" : "") + (traits.CondStore ? " CONDSTORE" : "")
        + (traits.ESearch ? " ESEARCH" : "") + (traits.SpecialUse ? " SPECIAL-USE" : "") + (traits.ListStatus ? " LIST-EXTENDED LIST-STATUS" : "") + (traits.Gmail ? " X-GM-EXT-1 AUTH=XOAUTH2 AUTH=OAUTHBEARER" : "")
        + (traits.TokensOnly ? " AUTH=OAUTHBEARER LOGINDISABLED" : " AUTH=PLAIN") + (server.Certificate != null && !wire.Secure ? " STARTTLS" : "");

    public async Task RunAsync(CancellationToken cancel)
    {
        if (server.Immediate) await wire.EncryptAsync();
        wire.Say($"* OK [CAPABILITY {Abilities}] ready");
        await wire.FlushAsync(cancel);
        while (await ReadAsync(cancel) is { } words)
        {
            string tag = words[0].Text;
            if (words.Count < 2) { wire.Say(tag + " BAD empty"); await wire.FlushAsync(cancel); continue; }
            string text = string.Join(' ', words.Skip(1).Select(w => w.ToString())), verb = words[1].Text.ToUpperInvariant();
            wire.Log(verb is "AUTHENTICATE" ? "AUTHENTICATE " + words[2].Text : verb == "LOGIN" ? "LOGIN" : text);
            var trap = server.Trapped(text);
            if (trap is { What: Fault.CutBefore }) { wire.Cut(); return; }
            if (trap is { What: Fault.Slow }) await Task.Delay(server.Pause, cancel);
            if (trap is { What: Fault.Refuse } refused) wire.Say(tag + " " + refused.Answer);
            else
            {
                string done;
                try { done = verb == "IDLE" ? await IdleAsync(tag, cancel) : await DoAsync(verb, words, cancel); }
                catch (Exception ex) when (ex is InvalidOperationException and not ObjectDisposedException or FormatException or ArgumentException) { done = "BAD " + ex.Message; lock (server.Problems) server.Problems.Add(text + ": " + ex); }
                if (trap is { What: Fault.CutAfter }) { wire.Cut(); return; }
                if (trap is { What: Fault.CutInAnswer }) { await wire.FlushAsync(cancel, half: true); wire.Cut(); return; }
                bool quiet = verb is "FETCH" or "STORE" or "SEARCH";
                if (verb is not ("SELECT" or "EXAMINE")) News(quiet);
                wire.Say(tag + " " + done);
            }
            await wire.FlushAsync(cancel);
            if (verb == "STARTTLS") await wire.EncryptAsync();
            if (verb == "LOGOUT") { wire.Cut(); return; }
        }
    }

    // Reading a command

    public sealed record Word(string Text, List<Word>? List = null, byte[]? Literal = null)
    {
        public override string ToString() => List != null ? "(" + string.Join(' ', List) + ")" : Literal != null && Literal.Length > 200 ? "{" + Literal.Length + "}" : Text;
    }

    async Task<List<Word>?> ReadAsync(CancellationToken cancel)
    {
        var stack = new Stack<List<Word>>();
        stack.Push([]);
        while (true)
        {
            var line = await wire.LineAsync(cancel);
            if (line == null) return null;
            int literal = -1;
            for (int i = 0; i < line.Length;)
            {
                char c = line[i];
                if (c == ' ') i++;
                else if (c == '(') { stack.Push([]); i++; }
                else if (c == ')') { var inner = stack.Pop(); stack.Peek().Add(new("", inner)); i++; }
                else if (c == '"')
                {
                    var text = new StringBuilder();
                    for (i++; line[i] != '"'; i++) text.Append(line[i] == '\\' ? line[++i] : line[i]);
                    i++; stack.Peek().Add(new(text.ToString()));
                }
                else if (c == '{' && line.EndsWith('}'))
                {
                    literal = int.Parse(line[(i + 1)..^1].TrimEnd('+'), CultureInfo.InvariantCulture);
                    if (!line.EndsWith("+}", StringComparison.Ordinal)) { wire.Say("+ go ahead"); await wire.FlushAsync(cancel); }
                    break;
                }
                else
                {
                    int from = i, depth = 0;
                    for (; i < line.Length && (depth > 0 || line[i] is not (' ' or '(' or ')')); i++) depth += line[i] == '[' ? 1 : line[i] == ']' ? -1 : 0;
                    stack.Peek().Add(new(line[from..i]));
                }
            }
            if (literal < 0) return stack.Peek();
            var bytes = await wire.BytesAsync(literal, cancel);
            stack.Peek().Add(new(Encoding.UTF8.GetString(bytes), null, bytes));
        }
    }

    // Commands

    async Task<string> DoAsync(string verb, List<Word> words, CancellationToken cancel)
    {
        bool byUid = verb == "UID";
        if (byUid) { words.RemoveAt(1); verb = words[1].Text.ToUpperInvariant(); }
        if (!signedIn && verb is not ("CAPABILITY" or "NOOP" or "LOGOUT" or "ID" or "STARTTLS" or "AUTHENTICATE" or "LOGIN")) return "BAD not signed in";
        switch (verb)
        {
            case "CAPABILITY": wire.Say("* CAPABILITY " + Abilities); return "OK";
            case "NOOP" or "CHECK" or "SUBSCRIBE" or "UNSUBSCRIBE" or "STARTTLS": return "OK";
            case "ID": wire.Say("* ID NIL"); return "OK";
            case "LOGOUT": wire.Say("* BYE bye"); return "OK";
            case "ENABLE": condstore = true; wire.Say("* ENABLED CONDSTORE"); return "OK";
            case "NAMESPACE": wire.Say($"* NAMESPACE ((\"{traits.Prefix}\" \"/\")) NIL NIL"); return "OK";
            case "AUTHENTICATE":
                signedIn = await StandInSignIn.CheckAsync(server, wire, $"AUTHENTICATE {words[2].Text}{(words.Count > 3 ? " " + words[3].Text : "")}", cancel);
                return signedIn ? $"OK [CAPABILITY {Abilities}] welcome" : "NO " + (server.Closed ?? "[AUTHENTICATIONFAILED] Invalid credentials (Failure)");
            case "LOGIN": signedIn = server.Closed == null && words[3].Text == server.Password; return signedIn ? "OK" : "NO " + (server.Closed ?? "[AUTHENTICATIONFAILED] Invalid credentials");
            case "IDLE": return "BAD";
            case "LIST": lock (mail.Gate) return List(words);
            case "STATUS": lock (mail.Gate) return Status(words);
            case "SELECT" or "EXAMINE": lock (mail.Gate) return Select(words, verb == "SELECT");
            case "CREATE":
                if (mail.Find(Plain(words[2].Text)) != null) return "NO [ALREADYEXISTS] exists";
                mail.Create(Plain(words[2].Text)); return "OK";
            case "RENAME": lock (mail.Gate) return Rename(words[2].Text, words[3].Text);
            case "DELETE":
                lock (mail.Gate) return mail.Find(Plain(words[2].Text)) is { } old ? Delete(old) : "NO [NONEXISTENT] no such folder";
            case "APPEND": return Append(words);
        }
        if (box == null) return "BAD no folder is open";
        switch (verb)
        {
            case "UNSELECT" or "CLOSE":
                if (verb == "CLOSE" && writable) mail.Expunge(box, _ => true);
                (box, _) = (null, 0); view.Clear(); return "OK";
            case "EXPUNGE":
                if (!writable) return "NO read-only";
                if (byUid && !traits.UidPlus) return "BAD unknown command";
                var some = byUid ? Set(words[2].Text, uid: true).Select(v => v.Slot.Uid).ToHashSet() : null;
                mail.Expunge(box, s => some == null || some.Contains(s.Uid));
                return "OK";
            case "SEARCH": lock (mail.Gate) return Search(words, byUid);
            case "FETCH": lock (mail.Gate) return Fetch(words, byUid);
            case "STORE": if (!writable) return "NO read-only"; lock (mail.Gate) return Store(words, byUid);
            case "COPY" or "MOVE":
                if (verb == "MOVE" && (!traits.Move || !writable)) return "BAD unknown command";
                return Carry(words, byUid, verb == "MOVE");
        }
        return "BAD unknown command";
    }

    string List(List<Word> words)
    {
        if (words.Skip(4).Any() && words[2].List != null) words.RemoveAt(2);
        string pattern = Plain(words[2].Text + words[3].Text), items = "";
        bool Matches(string name) => pattern == name || pattern == "*" || pattern == "%" && !name.Contains('/') || pattern.EndsWith('%') && name.StartsWith(pattern[..^1], StringComparison.Ordinal) && !name[(pattern.Length - 1)..].Contains('/')
            || pattern.EndsWith('*') && name.StartsWith(pattern[..^1], StringComparison.Ordinal) || pattern.Equals(name, StringComparison.OrdinalIgnoreCase) && name == "INBOX";
        if (pattern.Length == 0) { wire.Say("* LIST (\\Noselect) \"/\" \"\""); return "OK"; }
        var want = words.Skip(4).FirstOrDefault(w => w.List != null)?.List;
        if (want?.FindIndex(w => w.Text.Equals("STATUS", StringComparison.OrdinalIgnoreCase)) is >= 0 and var at) items = want[at + 1].ToString();
        foreach (var b in mail.Boxes.Where(b => Matches(b.Name) && !mail.Unlisted.Contains(b.Name)))
        {
            wire.Say($"* LIST ({(b.Holds ? "\\HasNoChildren" : "\\HasChildren \\Noselect")}{(traits.SpecialUse && b.Use.Length > 0 ? " " + b.Use : "")}) \"/\" {Name(b)}");
            if (items.Length > 0 && b.Holds) Tell(b, items);
        }
        return "OK";
    }

    static string Name(Box b) => Quoted(Utf7(b.Name));
    static string Quoted(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    public static string Utf7(string name)
    {
        var result = new StringBuilder();
        for (int i = 0; i < name.Length;)
        {
            if (name[i] is >= ' ' and <= '~') { result.Append(name[i] == '&' ? "&-" : name[i].ToString()); i++; continue; }
            int from = i;
            while (i < name.Length && name[i] is not (>= ' ' and <= '~')) i++;
            result.Append('&').Append(Convert.ToBase64String(Encoding.BigEndianUnicode.GetBytes(name[from..i])).TrimEnd('=').Replace('/', ',')).Append('-');
        }
        return result.ToString();
    }
    static string Plain(string name)
    {
        var result = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] != '&') { result.Append(name[i]); continue; }
            int close = name.IndexOf('-', i);
            string inner = name[(i + 1)..close].Replace(',', '/');
            result.Append(inner.Length == 0 ? "&" : Encoding.BigEndianUnicode.GetString(Convert.FromBase64String(inner.PadRight((inner.Length + 3) / 4 * 4, '='))));
            i = close;
        }
        return result.ToString();
    }

    void Tell(Box b, string items)
    {
        List<string> say = [];
        if (items.Contains("MESSAGES")) say.Add("MESSAGES " + b.Slots.Count);
        if (items.Contains("UIDNEXT")) say.Add("UIDNEXT " + b.Next);
        if (items.Contains("UIDVALIDITY")) say.Add("UIDVALIDITY " + b.Validity);
        if (items.Contains("UNSEEN")) say.Add("UNSEEN " + b.Slots.Count(s => !s.Letter.Flags.Contains("\\Seen")));
        if (items.Contains("HIGHESTMODSEQ") && traits.CondStore) say.Add("HIGHESTMODSEQ " + b.Mod);
        wire.Say($"* STATUS {Name(b)} ({string.Join(' ', say)})");
    }

    string Status(List<Word> words)
    {
        if (mail.Find(Plain(words[2].Text)) is not { Holds: true } b) return "NO [NONEXISTENT] no such folder";
        Tell(b, words[3].ToString());
        return "OK";
    }

    string Select(List<Word> words, bool write)
    {
        (box, _) = (null, 0); view.Clear();
        if (mail.Find(Plain(words[2].Text)) is not { Holds: true } b) return "NO [NONEXISTENT] no such folder";
        (box, writable, validity) = (b, write, b.Validity);
        view.AddRange(b.Slots.Select(s => (s, s.Mod)));
        condstore |= words.Count > 3 && words[3].ToString().Contains("CONDSTORE", StringComparison.OrdinalIgnoreCase);
        wire.Say("* FLAGS (\\Answered \\Flagged \\Draft \\Deleted \\Seen $Forwarded)");
        wire.Say($"* OK [PERMANENTFLAGS (\\Answered \\Flagged \\Draft \\Deleted \\Seen{(traits.Keywords ? " \\*" : "")})] kept");
        wire.Say($"* {view.Count} EXISTS"); wire.Say("* 0 RECENT");
        wire.Say($"* OK [UIDVALIDITY {b.Validity}] valid"); wire.Say($"* OK [UIDNEXT {b.Next}] next");
        wire.Say(traits.CondStore ? $"* OK [HIGHESTMODSEQ {b.Mod}] highest" : "* OK [NOMODSEQ] none");
        return write ? "OK [READ-WRITE]" : "OK [READ-ONLY]";
    }

    string Delete(Box old)
    {
        if (traits.Gmail) mail.Relabel(old.Name, null); else mail.Boxes.Remove(old);
        return "OK";
    }

    string Rename(string from, string to)
    {
        (from, to) = (Plain(from), Plain(to));
        if (mail.Find(from) is not { } moving) return "NO [NONEXISTENT] no such folder";
        if (mail.Find(to) != null) return "NO [ALREADYEXISTS] exists";
        foreach (var b in mail.Boxes.Where(b => b.Name.StartsWith(from + "/", StringComparison.Ordinal)).ToArray()) if (traits.Gmail) mail.Relabel(b.Name, to + b.Name[from.Length..]); else b.Name = to + b.Name[from.Length..];
        if (traits.Gmail) mail.Relabel(from, to);
        moving.Name = to;
        return "OK";
    }

    string Append(List<Word> words)
    {
        if (mail.Find(Plain(words[2].Text)) is not { } b) return "NO [TRYCREATE] no such folder";
        if (traits.Gmail && b.Use != "\\Drafts") return "NO Gmail keeps its own copy, so nothing should be stored here";
        var letter = mail.Deliver(b.Name, words[^1].Literal!, server.Now, string.Join(' ', words.Skip(3).FirstOrDefault(w => w.List != null)?.List?.Select(w => w.Text) ?? []), traits.Gmail ? "\\Draft" : "");
        lock (mail.Gate) return traits.UidPlus ? $"OK [APPENDUID {b.Validity} {b.Slots.First(s => s.Letter == letter).Uid}] kept" : "OK kept";
    }

    List<(int Number, Slot Slot)> Set(string set, bool uid)
    {
        lock (mail.Gate)
        {
            uint last = view.Count == 0 ? 0 : uid ? view[^1].Slot.Uid : (uint)view.Count;
            var ranges = set.Split(',').Select(r => r.Split(':')).Select(r => (A: r[0] == "*" ? last : uint.Parse(r[0]), B: r[^1] == "*" ? last : uint.Parse(r[^1]))).Select(r => (Low: Math.Min(r.A, r.B), High: Math.Max(r.A, r.B))).ToArray();
            return [.. view.Select((v, i) => (i + 1, v.Slot)).Where(v => ranges.Any(r => (uid ? v.Slot.Uid : (uint)v.Item1) is var n && n >= r.Low && n <= r.High))];
        }
    }

    string Search(List<Word> words, bool byUid)
    {
        bool extended = words.Any(w => w.Text.Equals("RETURN", StringComparison.OrdinalIgnoreCase));
        var terms = words.Skip(extended ? 4 : 2).ToList();
        if (terms is [{ Text: "CHARSET" }, ..]) terms.RemoveRange(0, 2);
        IEnumerable<(int Number, Slot Slot)> found = view.Select((v, i) => (i + 1, v.Slot)).Where(v => box!.Slots.Contains(v.Slot));
        for (int i = 0; i < terms.Count; i++)
        {
            string term = terms[i].Text.ToUpperInvariant();
            if (term == "ALL") continue;
            if (term == "UID") { var set = Set(terms[++i].Text, true).Select(s => s.Slot).ToHashSet(); found = found.Where(f => set.Contains(f.Slot)); }
            else if (term == "UNSEEN") found = found.Where(f => !f.Slot.Letter.Flags.Contains("\\Seen"));
            else if (term == "X-GM-RAW" && traits.Gmail) { string q = terms[++i].Text; found = found.Where(f => Raw(f.Slot.Letter, q)); }
            else if (term == "X-GM-MSGID" && traits.Gmail) { ulong id = ulong.Parse(terms[++i].Text); found = found.Where(f => f.Slot.Letter.Id == id); }
            else if (term == "HEADER")
            {
                string header = terms[++i].Text, value = terms[++i].Text;
                found = found.Where(f => f.Slot.Letter.Mime.Headers[header]?.Contains(value, StringComparison.OrdinalIgnoreCase) == true);
            }
            else return "BAD unknown search " + term;
        }
        var numbers = found.Select(f => byUid ? f.Slot.Uid : (uint)f.Number).ToArray();
        if (extended && traits.ESearch) wire.Say($"* ESEARCH (TAG \"{words[0].Text}\"){(byUid ? " UID" : "")} COUNT {numbers.Length}{(numbers.Length > 0 ? " ALL " + Ranges(numbers) : "")}");
        else wire.Say("* SEARCH" + string.Concat(numbers.Select(n => " " + n)));
        return "OK";
    }
    static bool Raw(Letter letter, string query) =>
        query == "in:inbox" ? letter.Labels.Contains("\\Inbox") : query.StartsWith("rfc822msgid:", StringComparison.Ordinal) ? letter.MessageId == query["rfc822msgid:".Length..].Trim('<', '>') : throw new InvalidOperationException("query " + query);
    static string Ranges(uint[] numbers)
    {
        List<string> ranges = [];
        for (int i = 0, from = 0; i < numbers.Length; i++)
            if (i + 1 == numbers.Length || numbers[i + 1] != numbers[i] + 1) { ranges.Add(from == i ? $"{numbers[i]}" : $"{numbers[from]}:{numbers[i]}"); from = i + 1; }
        return string.Join(',', ranges);
    }

    string Store(List<Word> words, bool byUid)
    {
        int at = 3;
        ulong? since = null;
        if (words[at].List is { } modifier) { since = ulong.Parse(modifier[1].Text); at++; }
        string what = words[at].Text.ToUpperInvariant();
        bool silent = what.EndsWith(".SILENT", StringComparison.Ordinal), labels = what.Contains("X-GM-LABELS");
        var values = (words[at + 1].List ?? [words[at + 1]]).Select(w => labels ? Plain(w.Text) : w.Text).ToArray();
        if (labels && !traits.Gmail) return "BAD unknown item";
        foreach (var (number, slot) in Set(words[2].Text, byUid))
        {
            if (!box!.Slots.Contains(slot) || since < slot.Mod) continue;
            var letter = slot.Letter;
            if (labels)
            {
                foreach (var label in values.Where(v => v[0] != '\\')) if (mail.Find(label) == null) mail.Create(label);
                mail.Label(letter, what[0] switch { '+' => letter.Labels.Union(values), '-' => letter.Labels.Except(values), _ => values });
            }
            else
            {
                var next = what[0] switch { '+' => letter.Flags.Union(values), '-' => letter.Flags.Except(values, StringComparer.OrdinalIgnoreCase), _ => values };
                var kept = next.Where(f => f[0] == '\\' || traits.Keywords || f == "$Forwarded").ToArray();
                // A server doesn't count it as a change when nothing changes.
                if (!letter.Flags.SetEquals(kept)) { letter.Flags.Clear(); letter.Flags.UnionWith(kept); mail.Bump(letter); }
                // The dangerous setting: a deleted mark in an ordinary Gmail folder takes effect at once.
                if (traits.Gmail && box.Use is not ("\\Trash" or "\\Junk") && letter.Flags.Contains("\\Deleted")) { mail.Expunge(box, s => s == slot); continue; }
            }
            if (!silent) Told(number, slot, labels ? "X-GM-LABELS" : "FLAGS");
            Seen(slot);
        }
        return "OK";
    }

    void Told(int number, Slot slot, string item) =>
        wire.Say($"* {number} FETCH (UID {slot.Uid} {item} ({(item == "FLAGS" ? string.Join(' ', slot.Letter.Flags) : StandInFetch.Labels(slot.Letter))}){(traits.CondStore && condstore ? $" MODSEQ ({slot.Mod})" : "")})");
    void Seen(Slot slot) { int i = view.FindIndex(v => v.Slot == slot); if (i >= 0) view[i] = (slot, slot.Mod); }

    string Carry(List<Word> words, bool byUid, bool move)
    {
        if (mail.Find(Plain(words[3].Text)) is not { Holds: true } to) return "NO [TRYCREATE] no such folder";
        List<uint> from = [], into = [];
        foreach (var (_, slot) in Set(words[2].Text, byUid))
        {
            lock (mail.Gate) if (!box!.Slots.Contains(slot)) continue;
            var made = move ? mail.Move(slot.Letter, box!, to) : mail.Copy(slot.Letter, to);
            if (made != null) { from.Add(slot.Uid); into.Add(made.Uid); }
        }
        string map = traits.UidPlus && from.Count > 0 ? $"[COPYUID {to.Validity} {string.Join(',', from)} {string.Join(',', into)}] " : "";
        if (move && map.Length > 0) { wire.Say("* OK " + map + "moved"); map = ""; }
        return "OK " + map + "done";
    }

    string Fetch(List<Word> words, bool byUid)
    {
        var items = (words[3].List ?? [words[3]]).Select(w => w).ToList();
        ulong since = words.Count > 4 && words[4].List is { } modifier && modifier[0].Text.Equals("CHANGEDSINCE", StringComparison.OrdinalIgnoreCase) ? ulong.Parse(modifier[1].Text) : 0;
        condstore |= since > 0;
        foreach (var (number, slot) in Set(words[2].Text, byUid))
        {
            if (!box!.Slots.Contains(slot) || slot.Mod <= since) continue;
            bool whole = items.Any(i => i.Text == "BODYSTRUCTURE");
            if (whole && mail.Spoiled.Contains(slot.Letter)) return "NO this message is damaged";
            if (whole && mail.Garbled.Contains(slot.Letter)) { wire.Say($"* {number} FETCH (UID {slot.Uid} ENVELOPE (NIL NIL (((\"x) BODYSTRUCTURE 7)"); continue; }
            wire.Say($"* {number} FETCH ({StandInFetch.Answer(slot, items, byUid, since > 0, out bool read)})");
            if (read && writable && slot.Letter.Flags.Add("\\Seen")) mail.Bump(slot.Letter);
        }
        return "OK";
    }

    /// <summary>What happened to the open folder since the last answer.</summary>
    void News(bool withoutRemovals)
    {
        lock (mail.Gate)
        {
            if (box == null || validity != box.Validity) return;
            if (!withoutRemovals)
                for (int i = view.Count - 1; i >= 0; i--) if (!box.Slots.Contains(view[i].Slot)) { wire.Say($"* {i + 1} EXPUNGE"); view.RemoveAt(i); }
            int before = view.Count;
            var known = view.Select(v => v.Slot).ToHashSet();
            foreach (var slot in box.Slots.Where(s => !known.Contains(s))) view.Add((slot, slot.Mod));
            if (view.Count != before) wire.Say($"* {view.Count} EXISTS");
            for (int i = 0; i < view.Count; i++) if (view[i].Slot.Mod != view[i].Mod) { Told(i + 1, view[i].Slot, "FLAGS"); view[i] = (view[i].Slot, view[i].Slot.Mod); }
        }
    }

    async Task<string> IdleAsync(string tag, CancellationToken cancel)
    {
        if (!traits.Idle) return "BAD unknown command";
        var woken = new SemaphoreSlim(0);
        void Wake() { try { woken.Release(); } catch (ObjectDisposedException) { } }
        mail.Touched += Wake;
        try
        {
            wire.Say("+ idling"); await wire.FlushAsync(cancel);
            // Where the connection ends first, nobody asks for this line any more. What became of it is looked at all the same.
            var end = wire.LineAsync(cancel); _ = end.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            while (true)
            {
                News(false); await wire.FlushAsync(cancel);
                if (await Task.WhenAny(end, woken.WaitAsync(cancel)) != end) continue;
                if (await end == null) throw new IOException("closed");
                wire.Log("DONE");
                if (server.Trapped("DONE") is { What: Fault.CutBefore or Fault.CutAfter }) { wire.Cut(); throw new IOException("cut"); }
                return "OK idled for " + tag;
            }
        }
        finally { mail.Touched -= Wake; }
    }
}
