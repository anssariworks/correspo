using System.Windows.Automation;

namespace Correspo.Shell;

/// <summary>What running a rule by hand would change in one folder, message by message. It is what the person is told before, and exactly what is done after.</summary>
sealed record RulePlan(MailFolder Folder, RuleFind Found, IReadOnlyList<MessageHeader> Read, IReadOnlyList<MessageHeader> Flag, IReadOnlyList<MessageHeader> Categorise, IReadOnlyList<MessageHeader> Copy, IReadOnlyList<MessageHeader> Move, string? Target)
{
    public int Count { get; } = new[] { Read, Flag, Categorise, Copy, Move }.SelectMany(l => l).Select(h => h.Key).Distinct().Count();
    public static IReadOnlyList<string> Categories(MailRule rule, MessageHeader h) => [.. h.Categories.Union(rule.Then.Category?.AsEnumerable() ?? [], StringComparer.CurrentCultureIgnoreCase)];

    public static RulePlan Make(MailRule rule, RuleFind found, MailFolder folder, string? bin)
    {
        IReadOnlyList<MessageHeader> Those(bool wanted, Func<MessageHeader, bool> open) => wanted ? [.. found.Fit.Where(open)] : [];
        var then = rule.Then; string? target = then.Delete ? bin : then.MoveTo;
        return new(folder, found, Those(then.MarkRead, h => h.Unread), Those(then.Flag, h => h.Flag.State != FlagState.Flagged), Those(then.Category != null, h => Categories(rule, h).Count > h.Categories.Count),
            Those(then.CopyTo != null && then.CopyTo != folder.Id, h => !found.Copied.Contains(h.Key)), Those(target != null && target != folder.Id, _ => true), target);
    }

    /// <summary>What a rule does that nobody can take back, or that Correspo has no command for. It is left to the mail that arrives.</summary>
    static RuleActions Left(RuleActions a) => new() { ForwardTo = a.ForwardTo, ForwardAsFileTo = a.ForwardAsFileTo, RedirectTo = a.RedirectTo, SetImportance = a.SetImportance, Purge = a.Purge, Unknown = a.Unknown };
    static RuleActions Done(RuleActions a) => new(a.MoveTo, a.CopyTo, a.MarkRead, a.Flag, a.Delete, a.Category);
    public static List<string> Doing(MailRule rule, Func<string, string?> folder) => RuleText.Actions(Done(rule.Then), folder);
    public static List<string> Leaving(MailRule rule) => RuleText.Actions(Left(rule.Then), _ => null);

    /// <summary>Why this rule can't be run by hand at all.</summary>
    public static string? Obstacle(MailRule rule, Func<string, string?> folder)
    {
        const string Still = " It goes on working for mail that arrives.";
        static RuleConditions Beyond(RuleConditions? c) => c == null ? new() : new() { HeaderContains = c.HeaderContains, Requested = c.Requested, Is = c.Is & ~RuleTrait.Plain, Unknown = c.Unknown };
        if (rule.Unsure) return "The mail service may not have described all of this rule, so Correspo can't tell which messages it is for." + Still;
        string[] open = [.. RuleText.Conditions(Beyond(rule.When)), .. RuleText.Conditions(Beyond(rule.Except))];
        if (open.Length > 0) return $"This rule depends on whether a message {Phrases.Or(open)}. Correspo doesn't keep that for mail that is already there, so it can't pick the right messages." + Still;
        if (RuleText.Broken(rule, folder)) return "Its folder no longer exists. Edit the rule to choose another.";
        return Doing(rule, folder).Count > 0 ? null : Leaving(rule) is { Count: > 0 } left ? $"All this rule does is {Phrases.And(left)}. By hand Correspo never sends mail on, deletes for good or changes the importance." + Still : "This rule changes no message by itself." + Still;
    }
}

public sealed partial class Desk
{
    /// <summary>Does by hand what a rule does to mail that arrives. The messages are the ones that were counted, whatever has arrived since.</summary>
    internal Task RunRuleAsync(MailRule rule, RulePlan plan) => StepAsync("Run rule", null, async step =>
    {
        const string Failed = "Run rule.";
        var changed = new HashSet<MessageKey>(); var now = new Dictionary<MessageKey, MessageKey>(); var back = new List<Func<IEnumerable<MailChange>>>();
        MessageKey Now(MessageHeader h) => now.GetValueOrDefault(h.Key, h.Key);
        async Task<List<MessageHeader>> Do(IReadOnlyList<MessageHeader> some, IEnumerable<MailChange> changes)
        {
            if (some.Count == 0) return [];
            var done = await ApplyAsync(changes, Failed, step); foreach (var r in done) { changed.Add(r.Key); if (r.NewKey is { } key) now[r.Key] = key; }
            var keys = done.Select(r => r.Key).ToHashSet(); return [.. some.Where(h => keys.Contains(h.Key))];
        }
        static MessageKey[] Of(IEnumerable<MessageHeader> some) => [.. some.Select(h => h.Key)];
        if (await Do(plan.Read, [new MailChange.SetUnread(Of(plan.Read), false)]) is { Count: > 0 } read) back.Add(() => [new MailChange.SetUnread([.. read.Select(Now)], true)]);
        if (await Do(plan.Flag, [new MailChange.SetFlag(Of(plan.Flag), new(FlagState.Flagged))]) is { Count: > 0 } flagged) back.Add(() => flagged.GroupBy(h => h.Flag).Select(g => new MailChange.SetFlag([.. g.Select(Now)], g.Key)));
        // Most messages carry the same categories, so they go together and not one by one.
        static string Same(IEnumerable<string> categories) => string.Join('\n', categories);
        if (await Do(plan.Categorise, plan.Categorise.GroupBy(h => Same(h.Categories)).Select(g => new MailChange.SetCategories(Of(g), RulePlan.Categories(rule, g.First()), g.First().Categories))) is { Count: > 0 } sorted)
            back.Add(() => sorted.GroupBy(h => Same(h.Categories)).Select(g => new MailChange.SetCategories([.. g.Select(Now)], g.First().Categories, RulePlan.Categories(rule, g.First()))));
        // A message that moves gets a new key, so moving comes last.
        if (plan.Copy.Count > 0) await Do(plan.Copy, [new MailChange.Copy(Of(plan.Copy), rule.Then.CopyTo!)]);
        if (plan.Move.Count > 0)
        {
            Removing?.Invoke(Of(plan.Move));
            if (await Do(plan.Move, [new MailChange.Move(Of(plan.Move), plan.Target!)]) is { Count: > 0 } moved) back.Add(() => [new MailChange.Move([.. moved.Select(Now)], plan.Folder.Id)]);
        }
        if (changed.Count == 0) return;
        string text = $"{Phrases.Quote(rule.Name)} changed {Plural(changed.Count, "message")} in {Phrases.Isolate(plan.Folder.Name)}.";
        if (back.Count > 0) Offer(step, text, "Run rule", () => ApplyAsync(back.SelectMany(b => b()), "Undo.")); else Say(text);
    }, "The rule did not finish.");
}

/// <summary>Chooses the folder for one manual run and says what will happen there, with the number of messages, before anything does.</summary>
sealed class RuleRunDialog : ToolDialog
{
    readonly ComboBox folders = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
    readonly TextBlock count = Wrapped("", "Ink", Type.Body).Id("Run.Count"), examples = Wrapped("", "Sub", Type.Secondary), note = Wrapped("", "Sub", Type.Secondary).Id("Run.Note");
    readonly Account account; readonly MailRule rule; readonly Button run; CancellationTokenSource search = new();
    public MailFolder? Folder => (folders.SelectedItem as ComboBoxItem)?.Tag as MailFolder;
    public RulePlan? Plan { get; private set; }
    internal string CountText => count.Text;
    internal string NoteText => note.Text;

    public RuleRunDialog(FrameWindow owner, Account account, RuleItem item) : base(owner, "Run this rule now", 480)
    {
        this.account = account; rule = item.Rule;
        var name = Put(LabelText("", "Ink", Type.Body, true)); name.Bidi(item.Rule.Name);
        Put(Wrapped(item.Sentence, "Sub", Type.Secondary), Space.X1);
        Put(LabelText("Folder", "Sub", Type.Secondary), Space.X5);
        foreach (var (f, depth) in Folders.Ordered(Desk.Work.Mailbox.Folders.Where(f => f.Account == account.Id && f.Kind is not (FolderKind.Outbox or FolderKind.Drafts))))
        {
            var icon = Symbol(Folders.Glyph(f.Kind), "Accent"); icon.Margin = new(depth * Space.X4, 0, Space.X2, 0);
            folders.Items.Add(new ComboBoxItem { Content = Line(icon, LabelText(f.Name)), Tag = f, IsSelected = f.Kind == FolderKind.Inbox }.Named(f.Name));
        }
        if (folders.SelectedIndex < 0) folders.SelectedIndex = 0;
        Put(folders.Named("Folder").Id("Run.Folder"), Space.X2);
        AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
        examples.MaxHeight = 3 * Space.X5; examples.TextTrimming = TextTrimming.CharacterEllipsis;
        Put(count, Space.X4); Put(examples, Space.X1); Put(note, Space.X3);
        run = Add("Run now", 1, () => Plan is { Count: > 0 }, true); Add("Cancel", -1);
        folders.SelectionChanged += (_, _) => _ = LookAsync();
        Loaded += (_, _) => { folders.Focus(); _ = LookAsync(); };
        Closed += (_, _) => search.Cancel();
    }

    async Task LookAsync()
    {
        search.Cancel(); var mine = search = new(); Plan = null; run.Gate("Correspo is still counting the messages."); examples.Show(false);
        if (Folder is not { } folder) return;
        var work = Desk.Work; string where = Phrases.Isolate(folder.Name); count.Text = $"Looking through {where}…"; note.Text = Always();
        try
        {
            var found = await work.Mailbox.FitsAsync(rule, account.Id, folder.Id, mine.Token); if (mine.IsCancellationRequested) return;
            var plan = RulePlan.Make(rule, found, folder, work.Folder(account.Id, FolderKind.Deleted)?.Id); int fit = found.Fit.Count;
            count.Text = found.Looked == 0 ? $"There are no messages in {where}." : fit == 0 ? $"None of the {Plural(found.Looked, "message")} in {where} fits this rule."
                : $"{fit:N0} of the {Plural(found.Looked, "message")} in {where} {(fit == 1 ? "fits" : "fit")} this rule." + (plan.Count == 0 ? " Everything it does there is already done." : plan.Count < fit ? $" It will be applied to {plan.Count:N0} of them. For the {(fit - plan.Count == 1 ? "other one" : $"other {fit - plan.Count:N0}")} everything is already done." : fit == 1 ? " It will be applied to that one." : " It will be applied to all of them.");
            if (plan.Count > 0) { examples.Text = "For example " + Phrases.And([.. found.Fit.Take(3).Select(h => Phrases.Quote(h.Subject.Length > 0 ? h.Subject : "(no subject)"))]) + "."; examples.Show(true); }
            var notes = new List<string>(); if (plan.Move.Count > 0 && rule.Then.Delete) notes.Add("What it deletes goes to Deleted Items.");
            if (found.Unclear > 0) notes.Add($"{Plural(found.Unclear, "message")} can't be judged yet, because {(found.Unclear == 1 ? "it hasn't" : "they haven't")} been read into Correspo completely. {(found.Unclear == 1 ? "It is" : "They are")} left alone.");
            if (!found.Complete) notes.Add("Correspo is still fetching older mail, so there may be more later.");
            if (plan.Copy.Count > 0 && plan.Count > 0) notes.Add(plan.Copy.Count == plan.Count && plan.Read.Count + plan.Flag.Count + plan.Categorise.Count + plan.Move.Count == 0 ? "The copies can't be taken back with Undo." : "Undo takes this back, except for the copies.");
            else if (plan.Count > 0) notes.Add("Undo takes this back.");
            if (Always() is { Length: > 0 } always) notes.Add(always);
            note.Text = string.Join(" ", notes); Plan = plan; run.Gate(plan.Count > 0 ? null : count.Text);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (!mine.IsCancellationRequested) { if (ex is not MailException) Desk.Record(ex); count.Text = "The messages could not be looked through. " + Desk.Explain(ex); run.Gate(count.Text); }
    }
    /// <summary>What is true whichever folder is chosen.</summary>
    string Always()
    {
        var parts = new List<string>();
        if (RulePlan.Leaving(rule) is { Count: > 0 } left) parts.Add($"Left out by hand: {Phrases.And(left)}. That happens only to mail that arrives.");
        const RuleTrait me = RuleTrait.ToMe | RuleTrait.CcMe | RuleTrait.ToOrCcMe | RuleTrait.NotToMe;
        if (new[] { rule.When, rule.Except }.Any(c => c != null && (c.OnlyToMe || (c.Is & me) != 0))) parts.Add($"You are {Phrases.Or([.. account.Identities.Select(i => i.Address.Address).Prepend(account.Address.Address).Distinct(StringComparer.OrdinalIgnoreCase)])} here.");
        if (!rule.Enabled) parts.Add("The rule stays off for new messages.");
        return string.Join(" ", parts);
    }
}
