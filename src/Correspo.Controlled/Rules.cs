namespace Correspo.Controlled;

/// <summary>Mailbox rules. They run on arrival, in order, and mean what they mean in Exchange.</summary>
static class Rules
{
    public static List<MailRule> All(Work w, string mailbox) =>
        w.Rows("SELECT body FROM rule WHERE mailbox=$1 ORDER BY position, id", r => Work.Unpack<MailRule>(r.GetString(0)), mailbox);

    public static MailRule Save(Work w, string mailbox, MailRule rule, MailRule? opened = null)
    {
        if (!string.IsNullOrEmpty(rule.Id))
        {
            var now = All(w, mailbox).Find(r => r.Id == rule.Id) ?? throw new MailException(MailError.NotFound, "That rule no longer exists.");
            if (opened != null) rule = FieldChanges.Onto(opened, rule, now, FieldChanges.Rule);
        }
        if (string.IsNullOrWhiteSpace(rule.Name)) throw new MailException(MailError.Invalid, "Give the rule a name.");
        if (rule.Then.Nothing) throw new MailException(MailError.Invalid, "Choose at least one thing for the rule to do.");
        foreach (var folder in new[] { rule.Then.MoveTo, rule.Then.CopyTo }.OfType<string>())
            if (Mailboxes.FolderOf(w, folder) is not { Kind: not FolderKind.Outbox } target || target.Account != mailbox) throw new MailException(MailError.NotFound, "The rule's folder no longer exists.");
        if (rule.Then.Outgoing.Any(p => !Reserved.Allows(p.Address))) throw new MailException(MailError.Invalid, Reserved.Refusal);
        if (string.IsNullOrEmpty(rule.Id)) rule = rule with { Id = w.NewId("r", mailbox) };
        w.Run("INSERT INTO rule VALUES($1, $2, $3, $4) ON CONFLICT(id) DO UPDATE SET position=excluded.position, body=excluded.body", rule.Id, mailbox, rule.Order, Work.Pack(rule));
        return rule;
    }

    public static void Delete(Work w, string mailbox, string id)
    {
        if (w.Run("DELETE FROM rule WHERE id=$1 AND mailbox=$2", id, mailbox) == 0) throw new MailException(MailError.NotFound, "That rule no longer exists.");
    }

    public static void OnArrival(Work w, string mailbox, MessageKey key, Parsed parsed)
    {
        foreach (var rule in All(w, mailbox).Where(r => r.Enabled))
        {
            // Every rule meets the message as the ones before it have left it. One that is deleted for good meets no more of them.
            if (Items.Get(w, key) is not { } item) break;
            if (RuleMatch.Fits(rule, Subject(w, mailbox, item, parsed)) != true) continue;
            Act(w, item, rule.Then, parsed);
            if (rule.Then.Stop) break;
        }
    }

    static RuleSubject Subject(Work w, string mailbox, MessageHeader item, Parsed parsed) => new(item, () => parsed.Text, address => Mailboxes.Find(w, address) == mailbox)
    {
        InternetHeaders = parsed.InternetHeaders, Others = parsed.Traits, Requested = parsed.Requested
    };

    static void Act(Work w, MessageHeader item, RuleActions then, Parsed parsed)
    {
        var key = item.Key;
        if (then.MarkRead && item.Unread) Items.Set(w, key, "unread", false);
        if (then.Flag && item.Flag.State != FlagState.Flagged) Items.SetFlag(w, key, new(FlagState.Flagged));
        string[] categories = [.. item.Categories.Concat(then.Category?.Select(c => c.Trim()).Where(c => c.Length > 0) ?? []).Distinct(StringComparer.CurrentCultureIgnoreCase)];
        if (categories.Length > item.Categories.Count) Items.Set(w, key, "categories", Work.Pack(categories));
        if (then.SetImportance is { } importance && importance != item.Importance) Items.Set(w, key, "head", Work.Pack(item with { Importance = importance }));
        if (then.CopyTo is { } copy && copy != item.FolderId && Mailboxes.FolderOf(w, copy) is { } into) Items.CopyTo(w, key, into);
        // Nothing automatic may go round in circles, and what goes on has to be read before the message itself can go.
        if (!parsed.Automatic && then.Outgoing.Any())
        {
            var mime = Items.Mime(w, key.Id);
            // The practice service attaches the original to every forward, so its two kinds of forward are one.
            foreach (var to in new[] { then.ForwardTo, then.ForwardAsFileTo }.OfType<RulePeople>().SelectMany(p => p)) w.Then(() => Notices.Forward(w, key.Account, parsed.Header, mime, to.Address));
            if (then.RedirectTo is { } others) w.Then(() => Notices.Redirect(w, key.Account, mime, others));
        }
        var target = then.Delete ? Mailboxes.Folder(w, key.Account, FolderKind.Deleted) : then.MoveTo;
        if (then.Purge) Items.Remove(w, key);
        else if (target != null && target != item.FolderId && Mailboxes.FolderOf(w, target) != null) Items.Set(w, key, "folder", target);
    }
}

/// <summary>Automatic replies: one per sender and period, never to lists, machines or the mailbox itself.</summary>
static class AutomaticAnswers
{
    static readonly AutomaticReplies Default = new(AutoReplyMode.Off, null, null, "", "", ExternalAudience.None);

    public static AutomaticReplies Get(Work w, string mailbox) => w.Text("SELECT replies FROM mailbox WHERE id=$1", mailbox) is { } json ? Work.Unpack<AutomaticReplies>(json) : Default;

    public static AutomaticReplies Set(Work w, string mailbox, AutomaticReplies value, AutomaticReplies? opened = null)
    {
        if (opened != null) value = FieldChanges.Onto(opened, value, Get(w, mailbox).At(w.Now), FieldChanges.Replies);
        if (value.Mode == AutoReplyMode.Scheduled && (value.Start is not { } start || value.End is not { } end || end <= start))
            throw new MailException(MailError.Invalid, "Choose a start and a later end for scheduled automatic replies.");
        var old = Get(w, mailbox);
        // Correcting the wording must not answer everybody twice. Switching on again, or a new schedule, starts afresh.
        bool afresh = (old.Mode, old.Start, old.End) != (value.Mode, value.Start, value.End);
        w.Run("UPDATE mailbox SET replies=$1, period=period+$2 WHERE id=$3", Work.Pack(value), afresh, mailbox);
        w.Touched.Add(mailbox);
        return value;
    }

    public static void Consider(Work w, Drop drop, Parsed parsed)
    {
        var mailbox = drop.Mailbox!;
        var from = parsed.Header.From;
        var settings = Get(w, mailbox);
        bool on = settings.Mode switch { AutoReplyMode.On => true, AutoReplyMode.Scheduled => settings.Start <= w.Now && w.Now < settings.End, _ => false };
        if (!on || !drop.Direct || parsed.Automatic || parsed.Header.Kind == ItemKind.MeetingResponse || !Reserved.Allows(from.Address) || Mailboxes.Find(w, from.Address) == mailbox
            || w.Text("SELECT address FROM list WHERE address=$1", from.Address.ToLowerInvariant()) != null) return;
        bool inside = Mailboxes.Organisation(from.Address) == Mailboxes.Organisation(mailbox);
        var html = inside ? settings.InternalHtml : settings.ExternalHtml;
        if (string.IsNullOrWhiteSpace(Parsed.PlainText(html))) return;
        if (!inside && !(settings.Audience == ExternalAudience.Everyone || (settings.Audience == ExternalAudience.Contacts && People.Contacts(w, mailbox).Any(p => p.Address.Same(from.Address))))) return;
        if (w.Run("INSERT OR IGNORE INTO answered SELECT id, $2, period FROM mailbox WHERE id=$1", mailbox, from.Address.ToLowerInvariant()) == 0) return;
        w.Then(() => Notices.AutomaticReply(w, mailbox, parsed.Header, html));
    }

    /// <summary>A schedule that has run out switches itself off.</summary>
    public static void EndDue(Work w)
    {
        foreach (var mailbox in w.Rows("SELECT id FROM mailbox WHERE replies IS NOT NULL", r => r.GetString(0)))
            if (Get(w, mailbox) is { Mode: AutoReplyMode.Scheduled } settings && settings.End <= w.Now)
            {
                w.Run("UPDATE mailbox SET replies=$1 WHERE id=$2", Work.Pack(settings with { Mode = AutoReplyMode.Off }), mailbox);
                w.Touched.Add(mailbox);
            }
    }
}

/// <summary>Personal contacts and the organisation's directory.</summary>
static class People
{
    public static List<Person> Contacts(Work w, string mailbox) =>
        [.. w.Rows("SELECT id, person FROM contact WHERE mailbox=$1", r => Work.Unpack<Person>(r.GetString(1)) with { Id = r.GetString(0) }, mailbox)
            .OrderBy(p => p.Address.Display, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Contacts first, then colleagues and groups of the same organisation. Matches at the start of a word rank higher.</summary>
    public static List<Person> Search(Work w, string mailbox, string text, int limit)
    {
        var organisation = "%@" + Mailboxes.Organisation(mailbox);
        var colleagues = w.Rows("SELECT person FROM mailbox WHERE id LIKE $1 ORDER BY position", r => Work.Unpack<Person>(r.GetString(0)), organisation);
        var groups = w.Rows("SELECT address, name FROM list WHERE address LIKE $1", r => new MailAddress(r.GetString(1), r.GetString(0)), organisation)
            .Select(g => new Person(g, Group: true, Members: Mailboxes.Members(w, g.Address.ToLowerInvariant())));
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. Contacts(w, mailbox).Concat(colleagues).Concat(groups).DistinctBy(p => p.Address.Address, StringComparer.OrdinalIgnoreCase)
            .Select(p => (Person: p, Rank: words.Length == 0 ? 1 : words.Min(word => Rank(p, word)))).Where(x => x.Rank > 0)
            .OrderByDescending(x => x.Rank).Take(Math.Max(0, limit)).Select(x => x.Person)];
    }

    static int Rank(Person p, string word)
    {
        var compare = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
        const System.Globalization.CompareOptions Loose = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
        if (p.Address.Name.Split(' ').Append(p.Address.Address).Any(part => compare.IsPrefix(part, word, Loose))) return 2;
        return new[] { p.Address.Name, p.Address.Address, p.Title, p.Company, p.Department }.Any(field => field != null && compare.IndexOf(field, word, Loose) >= 0) ? 1 : 0;
    }

    public static Person Save(Work w, string mailbox, Person person, Person? opened = null)
    {
        if (string.IsNullOrWhiteSpace(person.Address.Address) && string.IsNullOrWhiteSpace(person.Address.Name)) throw new MailException(MailError.Invalid, "Give the contact a name or an address.");
        if (person.Id == null) person = person with { Id = w.NewId("c", mailbox) };
        else if (w.Text("SELECT mailbox FROM contact WHERE id=$1", person.Id) != mailbox) throw new MailException(MailError.NotFound, "That contact no longer exists.");
        else if (opened != null) person = FieldChanges.Onto(opened, person, Contacts(w, mailbox).First(p => p.Id == person.Id), FieldChanges.Contact);
        w.Run("INSERT INTO contact VALUES($1, $2, $3) ON CONFLICT(id) DO UPDATE SET person=excluded.person", person.Id, mailbox, Work.Pack(person));
        w.Touched.Add(mailbox);
        return person;
    }

    public static void Delete(Work w, string mailbox, string id)
    {
        if (w.Run("DELETE FROM contact WHERE id=$1 AND mailbox=$2", id, mailbox) == 0) throw new MailException(MailError.NotFound, "That contact no longer exists.");
        w.Touched.Add(mailbox);
    }
}
