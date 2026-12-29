using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using static Correspo.Verify.ToolBench;

namespace Correspo.Verify;

/// <summary>The practice service, whose automatic replies can be stored and then not be read back.</summary>
class Mute : DispatchProxy
{
    interface IWhole : IMailProvider, IDirectory, ICalendar, IAutomaticReplies, IMailRules;
    object inner = null!; static bool stored;
    /// <summary>After the next time they are stored, nobody can say what they are.</summary>
    public static bool Armed;
    public static IMailProvider Around(IMailProvider provider) { Armed = stored = false; var p = Create<IWhole, Mute>(); ((Mute)(object)p).inner = provider; return p; }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == nameof(IAutomaticReplies.SetAutomaticRepliesAsync) && Armed) stored = true;
        if (method.Name == nameof(IAutomaticReplies.AutomaticRepliesAsync) && stored) { Armed = stored = false; return Task.FromException<AutomaticReplies>(new MailException(MailError.Timeout, "The mailbox did not answer in time.")); }
        return method.Invoke(inner, args);
    }
}

/// <summary>
/// Rules, automatic replies and contacts that are changed on another device while they are on screen here. Only what was changed here is stored, and what was changed there stays.
/// </summary>
sealed class ElsewhereChecks : IChecks
{
    public string Area => "Changed elsewhere";
    public int Minimum => 18;
    public int Order => 607;
    public TimeSpan Limit => TimeSpan.FromMinutes(4);

    public async Task RunAsync(Suite suite)
    {
        // The very first start, and the mail service takes a second to name its accounts. The page of the rules opens right after it, and has to know them.
        await using var w = await World.OpenAsync(suite, "elsewhere", prefs: p => p.Theme = "Light", wrap: Mute.Around, prepare: s => s.Faults.Latency = TimeSpan.FromSeconds(1)); w.Service.Faults.Latency = TimeSpan.Zero; await using var phone = w.Service.Connect(Sam); var said = new List<string>(); w.Desk.Noticed += n => said.Add(n.Text); int answer = 0; Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answer;
        try { await RulesAsync(suite, w, (IMailRules)phone, v => answer = v); await RepliesAsync(suite, w, (IAutomaticReplies)phone, said); await ContactsAsync(suite, w, (IDirectory)phone, v => answer = v); }
        finally { Dialog.Answer = null; }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    static async Task RulesAsync(Suite suite, World w, IMailRules phone, Action<int> answer)
    {
        foreach (var old in await phone.RulesAsync(Sam, default)) await phone.DeleteRuleAsync(Sam, old.Id, default);
        foreach (var (name, i) in new[] { "Proofs", "Invoices", "Kiln" }.Select((n, i) => (n, i))) await phone.SaveRuleAsync(Sam, new("", name, true, i + 1, new(SubjectContains: name.ToLowerInvariant()), null, new(MarkRead: true)), default);
        async Task<MailRule> Rule(string name) => (await phone.RulesAsync(Sam, default)).Single(r => r.Name == name); async Task<string> Order() => string.Join(", ", (await phone.RulesAsync(Sam, default)).OrderBy(r => r.Order).Select(r => r.Name));
        var frame = await OpenAsync<PreferencesWindow>(() => Tools.Rules(w.Main)); var page = frame.Rules!; await World.UntilAsync(() => page.Items.Count == 3, "the rules");
        async Task Choose(string name) { page.List.SelectedItem = page.Items.Single(i => i.Rule.Name == name); await World.SettleAsync(80); }
        async Task Settled() { await World.SettleAsync(400); await World.UntilAsync(() => page.Named("Rules.New").IsEnabled, "the page"); }

        // Switched off with the space bar, moved with its button.
        await Choose("Proofs"); await phone.SaveRuleAsync(Sam, (await Rule("Proofs")) with { When = new(SubjectContains: "cover"), Then = new(Flag: true) }, default); page.List.FocusRow(page.Items.Single(i => i.Rule.Name == "Proofs")); World.Key(page.List, Key.Space); await Settled(); var now = await Rule("Proofs");
        suite.Check(!now.Enabled && now.When.SubjectContains == "cover" && now.Then.Flag, "switching a rule off leaves what was changed in it elsewhere", now.ToString());
        await Choose("Kiln"); await phone.SaveRuleAsync(Sam, (await Rule("Kiln")) with { Then = new(Category: "Print") }, default); await phone.SaveRuleAsync(Sam, (await Rule("Invoices")) with { Enabled = false }, default); page.Press("Rules.Up"); await Settled();
        suite.Equal("Proofs, Kiln, Invoices", await Order(), "a rule moves up"); suite.Check((await Rule("Kiln")).Then.Category != null && !(await Rule("Invoices")).Enabled, "and neither of the two that change places gets an old copy back", $"{await Rule("Kiln")} {await Rule("Invoices")}");
        // Moved elsewhere first: up means up from where it is.
        await Choose("Invoices"); await phone.SaveRuleAsync(Sam, (await Rule("Proofs")) with { Order = 9 }, default); page.Press("Rules.Up"); await Settled(); suite.Equal("Invoices, Kiln, Proofs", await Order(), "after a new order elsewhere, up is counted from where the rule is now");
        await Choose("Kiln"); await phone.DeleteRuleAsync(Sam, (await Rule("Kiln")).Id, default); World.Key(page.List, Key.Space); await Settled(); suite.Check((await phone.RulesAsync(Sam, default)).Count == 2 && page.Items.Count == 2, "a rule deleted elsewhere isn't brought back by switching it", await Order());

        // In its window.
        async Task<RuleEditor> Edit(string name) { await Choose(name); return await OpenAsync<RuleEditor>(() => page.Press("Rules.Edit")); } static void Type(RuleEditor e, string id, string text) { e.UpdateLayout(); World.ById<TextBox>(e, id).Text = text; }
        var editor = await Edit("Invoices"); await phone.SaveRuleAsync(Sam, (await Rule("Invoices")) with { Enabled = true, Then = new(Flag: true) }, default); Type(editor, "When.Subject", "bill"); Dialog.Asked.Clear(); editor.Press("Dialog.Save rule"); await ClosedAsync(editor); await Settled(); now = await Rule("Invoices");
        suite.Check(now.Enabled && now.Then.Flag && now.When.SubjectContains!.Contains("bill") && Dialog.Asked.Count == 0, "a rule edited here keeps what was changed in another part of it elsewhere", now.ToString());
        editor = await Edit("Invoices"); await phone.SaveRuleAsync(Sam, now with { When = new(SubjectContains: "receipt") }, default); Type(editor, "When.Subject", "statement"); Dialog.Asked.Clear(); answer(1); editor.Press("Dialog.Save rule"); await World.SettleAsync(400); now = await Rule("Invoices");
        suite.Check(Dialog.Asked.Any(a => a.StartsWith("Changed somewhere else")) && now.When.SubjectContains == "receipt" && editor.IsVisible, "the same part changed on both sides is asked about before it is replaced", string.Join("; ", Dialog.Asked));
        answer(0); if (editor.IsVisible) { editor.Press("Dialog.Save rule"); await ClosedAsync(editor); } await Settled(); suite.Check((await Rule("Invoices")).When.SubjectContains!.Contains("statement"), "and is replaced when that is the choice"); frame.Close(); await ClosedAsync(frame);
    }

    static async Task RepliesAsync(Suite suite, World w, IAutomaticReplies phone, List<string> said)
    {
        async Task<(PreferencesWindow Window, AutoReplyPage Page)> Open()
        {
            var window = await OpenAsync<PreferencesWindow>(() => Tools.AutomaticReplies(w.Main)); await World.UntilAsync(() => window.Replies != null, "the page"); await window.Replies!.Ready; await World.UntilAsync(() => window.Replies.EditorReady(0), "the text", 25); await World.SettleAsync(150); return (window, window.Replies);
        }
        async Task Save(PreferencesWindow window) { said.Clear(); World.Click(window.SaveButton); await World.SettleAsync(900); } Task<AutomaticReplies> Now() => phone.AutomaticRepliesAsync(Sam, default); async Task Shut(PreferencesWindow p) { if (p.IsVisible) { p.Replies?.Forget(); p.Close(); } await ClosedAsync(p); }
        // As Microsoft leaves it: the period is over and still stands there as a schedule.
        var start = w.Desk.Work.Now.AddDays(-9); await phone.SetAutomaticRepliesAsync(Sam, new(AutoReplyMode.Scheduled, start, start.AddDays(5), "<p>I am on leave.</p>", "<p>Away.</p>", ExternalAudience.Everyone), default);
        var (window, page) = await Open(); suite.Check(page.StatementText.StartsWith("The schedule ended") && page.Mode.Selected == (int)AutoReplyMode.Off, "after their period the page shows the replies as off, and says when it ended", $"{page.StatementText} {page.Mode.Selected}");
        await TypeAsync(page.EditorOf(0)!, "I am on leave, ask Priya."); await Save(window); var now = await Now(); suite.Check(now.InternalHtml.Contains("ask Priya"), "correcting the text after the period stores the text", now.ToString());
        suite.Check(!(now.Mode == AutoReplyMode.On || now.Mode == AutoReplyMode.Scheduled && now.End > w.Desk.Work.Now), "and starts no new period", now.ToString()); int before = w.Held(Dana, "Automatic reply: Are you there").Count; await w.SendAsync(Dana, Sam, "Are you there"); await World.SettleAsync(200); suite.Equal(before, w.Held(Dana, "Automatic reply: Are you there").Count, "nobody gets an answer"); await Shut(window);

        // Stored, but not read back.
        (window, page) = await Open(); await TypeAsync(page.EditorOf(0)!, "Stored all the same."); Mute.Armed = true; await Save(window); suite.Check((await Now()).InternalHtml.Contains("Stored all the same") && !said.Any(s => s.Contains("not saved")) && said.Contains("Automatic replies saved"), "replies that were stored are never reported as not saved", string.Join("; ", said)); Mute.Armed = false; await Shut(window);

        // Another part changed elsewhere, with words here that aren't saved yet.
        (window, page) = await Open(); await TypeAsync(page.EditorOf(0)!, "Written here."); await phone.SetAutomaticRepliesAsync(Sam, (await Now()) with { Mode = AutoReplyMode.On, Audience = ExternalAudience.Contacts, ExternalHtml = "<p>From the phone.</p>" }, default); await World.SettleAsync(300); await Save(window); now = await Now();
        suite.Check(now.InternalHtml.Contains("Written here") && now.ExternalHtml.Contains("From the phone") && now is { Mode: AutoReplyMode.On, Audience: ExternalAudience.Contacts }, "what was changed in the replies elsewhere stays when a text is corrected here", now.ToString()); await Shut(window); await phone.SetAutomaticRepliesAsync(Sam, now with { Mode = AutoReplyMode.Off }, default);
    }

    static async Task ContactsAsync(Suite suite, World w, IDirectory phone, Action<int> answer)
    {
        var kept = await phone.SaveContactAsync(Sam, new(new("Hala Mansour", "hala@tarjama.example"), "Editor", "Tarjama House", Phone: "+962 6 555 0142"), default); async Task<Person> Now() => (await phone.ContactsAsync(Sam, default)).Single(p => p.Id == kept.Id);
        var window = await OpenAsync<PeopleWindow>(() => Entry(Tools.Menu(w.Main), "Menu.People").Pick()); window.Query.Text = "hala"; await World.UntilAsync(() => window.Picked?.Person.Id == kept.Id && window.Items.Count < 5, "the contact");
        async Task<PersonEditor> Edit() { await World.SettleAsync(200); return await OpenAsync<PersonEditor>(() => window.Press("People.Edit")); } static void Type(PersonEditor e, string id, string text) => World.ById<TextBox>(e, "Person." + id).Text = text;
        var editor = await Edit(); await phone.SaveContactAsync(Sam, (await Now()) with { Address = new("Hala Mansour", "hala@new.example"), Notes = "Moved in January" }, default); Type(editor, "Phone", "+962 6 555 0199"); Dialog.Asked.Clear(); editor.Press("Dialog.Save contact"); await ClosedAsync(editor); var now = await Now();
        suite.Check(now is { Phone: "+962 6 555 0199", Notes: "Moved in January", Address.Address: "hala@new.example" } && Dialog.Asked.Count == 0, "a new number here and a new address elsewhere are both there afterwards", now.ToString());
        await World.UntilAsync(() => window.Picked?.Person.Phone == "+962 6 555 0199", "the changed contact"); editor = await Edit(); await phone.SaveContactAsync(Sam, now with { Phone = "+962 7 000 0001" }, default); Type(editor, "Phone", "+962 7 000 0002"); Dialog.Asked.Clear(); answer(1); editor.Press("Dialog.Save contact"); await World.SettleAsync(400); string asked = string.Join("; ", Dialog.Asked);
        suite.Check(asked.Contains("+962 7 000 0001") && asked.Contains("+962 7 000 0002") && (await Now()).Phone == "+962 7 000 0001" && editor.IsVisible, "two new numbers are asked about, with both", asked);
        answer(0); if (editor.IsVisible) { editor.Press("Dialog.Save contact"); await ClosedAsync(editor); } suite.Equal("+962 7 000 0002", (await Now()).Phone, "and the one from here is stored when that is the choice"); window.Close(); await ClosedAsync(window);
    }
}
