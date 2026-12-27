using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using static Correspo.Verify.ToolBench;

namespace Correspo.Verify;

/// <summary>Contacts, the directory and what can be started from a person.</summary>
sealed class PeopleFlow : IChecks
{
    public string Area => "Tools people";
    public int Minimum => 35;
    public TimeSpan Limit => TimeSpan.FromMinutes(5);

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "people", prefs: p => p.Theme = "Light");
        var main = w.Main; var directory = (IDirectory)w.Desk.Work.Provider; var said = new List<string>(); w.Desk.Noticed += n => said.Add(n.Text);
        async Task<IReadOnlyList<Person>> Contacts() => await directory.ContactsAsync(Sam, default);
        int saved = (await Contacts()).Count;

        var window = await OpenAsync<PeopleWindow>(() => Entry(Tools.Menu(main), "Menu.People").Pick());
        await World.UntilAsync(() => window.Items.Count > saved, "people");
        suite.Check(window.Items.Any(p => p.Person.Group) && window.Items.Any(p => p.Person is { Id: null, Group: false }) && window.Items.Count(p => p.Person.Id != null) == saved, "The list holds contacts, colleagues and groups");
        suite.Equal(window.Items.Count, window.Items.Select(p => p.Person.Address.Address.ToLowerInvariant()).Distinct().Count(), "Someone who is a contact and a colleague appears once");
        suite.Equal("Ctrl+3", Entry(Tools.Menu(main), "Menu.People").InputGestureText, "The menu shows the shortcut");
        // The number of results alone may already be right from the search before.
        bool Shown(string address) => window.Items.Count < 5 && window.Picked?.Person.Address.Same(address) == true;
        async Task Find(string text, Func<bool> done) { window.Query.Text = text; await World.UntilAsync(done, "people matching " + text); await World.SettleAsync(150); }

        await Find("dana", () => Shown(Dana));
        suite.Equal(Dana, window.Picked?.Person.Address.Address, "Search finds a person and shows them");
        suite.Check(window.Detail.Text().Contains("Dana Whitfield") && World.ById<Button>(window, "Person.Field.Email").IsVisible, "The pane shows name and address");
        {
            // A person's circle wears the tint it has in the list of mail and in the reader: one person, one colour, everywhere.
            var circles = World.All<Border>(window).Where(b => b.IsVisible && b.Width > 0 && b.CornerRadius.TopLeft == b.Width / 2 && b.Child is TextBlock { Text: "DW" }).ToList();
            suite.Check(circles.Count >= 2 && circles.All(c => ReferenceEquals(c.Background, Faces.Tint(Dana))) && Faces.Tint(Dana) is System.Windows.Media.SolidColorBrush { Color.A: > 0 and < 255 }, "A person's circle has the same tint here as in the list of mail, in the row and in the pane", $"{circles.Count} circles, {string.Join(", ", circles.Select(c => c.Background))}");
        }
        var wipe = World.All<Button>(window).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Clear search");
        suite.Check(wipe.IsVisible && wipe.ActualWidth >= Metric.IconButton - .5 && wipe.ActualHeight >= Metric.IconButton - .5, "The button that clears the search is a full-size icon button", $"{wipe.ActualWidth:0.#}x{wipe.ActualHeight:0.#}");
        await ShotsAsync(w, suite, window, "people");
        await Find("ellery", () => Shown(Tom));
        suite.Equal(Tom, window.Picked?.Person.Address.Address, "Search also covers the directory");
        await Find("zzzz", () => window.Items.Count == 0);
        suite.Check(window.Text().Contains("No one matches “zzzz”") && window.Detail.Children.Count == 0 && !window.Named("People.Mail").IsEnabled, "A search without results says so and offers nothing to act on");

        // Groups.
        await Find(Team, () => window.Picked?.Person.Group == true && window.Items.Count == 1);
        var members = World.All<Button>(window.Detail).Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Person.Member").ToList();
        suite.Equal(window.Picked!.Person.Members!.Count, members.Count, "A group lists its members");
        await World.ShotAsync(window, Path.Combine(suite.Evidence, "people-group-light.png"));
        World.Click(members.First(m => Help(m).Contains(Tom))); await World.UntilAsync(() => window.Picked?.Person.Address.Same(Tom) == true, "the member");
        suite.Check(!window.Named("People.Edit").IsEnabled && Help(window.Named("People.Edit")).Contains("comes from the directory"), "A member opens as a person whose directory entry can't be edited here", Help(window.Named("People.Edit")));
        window.Query.Text = ""; await World.UntilAsync(() => window.Items.Count > saved, "everyone");

        // New contact.
        var editor = await OpenAsync<PersonEditor>(() => window.Press("People.New"));
        void Type(string id, string text) => World.ById<TextBox>(editor, "Person." + id).Text = text;
        editor.Press("Dialog.Save contact"); await World.SettleAsync(80); suite.Equal("Enter a name or an email address.", editor.ErrorText, "An empty contact is refused");
        Type("Name", "هالة منصور"); Type("Email", "hala@"); editor.Press("Dialog.Save contact"); await World.SettleAsync(80);
        suite.Check(editor.ErrorText.StartsWith("Enter a complete email address"), "An incomplete address is refused", editor.ErrorText);
        Type("Email", Dana); editor.Press("Dialog.Save contact"); await World.SettleAsync(80);
        suite.Check(editor.ErrorText.Contains("already has this address"), "An address that is already a contact is refused", editor.ErrorText);
        Type("Email", "hala@tarjama.example"); Type("Title", "محررة"); Type("Company", "Tarjama House"); Type("Phone", "+962 6 555 0142"); Type("Notes", "Prefers WhatsApp voice notes.\nBack in January.");
        await ShotsAsync(w, suite, editor, "person-editor");
        window.Query.Text = "dana"; await World.SettleAsync(300);
        editor.Press("Dialog.Save contact"); await ClosedAsync(editor); await World.UntilAsync(() => window.Picked?.Person.Address.Address == "hala@tarjama.example", "the new contact");
        var hala = (await Contacts()).SingleOrDefault(p => p.Address.Address == "hala@tarjama.example");
        suite.Check(hala is { Title: "محررة", Company: "Tarjama House", Phone: "+962 6 555 0142" } && hala.Address.Name == "هالة منصور" && hala.Notes!.Contains("January"), "The new contact is stored with every field", hala?.ToString());
        suite.Equal("", window.Query.Text, "The search is cleared when it would hide the new contact");
        suite.Check(World.ById<TextBlock>(window, "Person.Shown").FlowDirection == FlowDirection.RightToLeft, "An Arabic name is laid out right to left");
        await World.ShotAsync(window, Path.Combine(suite.Evidence, "people-arabic-light.png"));

        editor = await OpenAsync<PersonEditor>(() => World.Key(window.List, Key.Enter)); Type("Phone", "+962 6 555 0199"); editor.Press("Dialog.Save contact"); await ClosedAsync(editor);
        suite.Check((await Contacts()).Single(p => p.Id == hala!.Id) is { Phone: "+962 6 555 0199", Company: "Tarjama House" } && (await Contacts()).Count == saved + 1, "Editing changes the same contact");
        Dialog.Asked.Clear(); Dialog.Answer = (_, _) => -1; window.Press("People.Delete"); await World.SettleAsync(150);
        suite.Check((await Contacts()).Count == saved + 1 && Dialog.Asked.Single().Contains("هالة منصور"), "Deleting names the contact and can be cancelled");
        Dialog.Answer = (_, _) => 0; window.Press("People.Delete"); await World.UntilAsync(() => window.Items.All(p => p.Person.Id != hala!.Id), "the deletion"); Dialog.Answer = null;
        suite.Check((await Contacts()).Count == saved && window.Picked != null, "A deleted contact is gone and its neighbour is selected");

        // Keep a colleague as a contact.
        await Find("ellery", () => Shown(Tom)); editor = await OpenAsync<PersonEditor>(() => window.Press("People.Keep"));
        suite.Equal(Tom, World.ById<TextBox>(editor, "Person.Email").Text, "Adding a colleague starts with the directory's details");
        editor.Press("Dialog.Save contact"); await ClosedAsync(editor); await World.UntilAsync(() => window.Picked?.Person.Id != null, "the colleague as a contact");
        suite.Check((await Contacts()).Count(p => p.Address.Same(Tom)) == 1 && window.Items.Count == 1, "The colleague is now a contact and still listed once");
        ToolBench.Pick(window.Scope, 1); window.Query.Text = ""; await World.UntilAsync(() => window.Items.Count == saved + 1, "contacts only");
        suite.Check(window.Items.All(p => p.Person.Id != null), "Contacts shows only saved people");

        // Mail, meetings and finding mail.
        await Find("dana", () => Shown(Dana)); window.Press("People.Mail");
        await World.UntilAsync(() => w.Desk.Windows.OfType<DraftWindow>().FirstOrDefault()?.Compose.Ready == true, "the new message", 25);
        var draft = w.Desk.Windows.OfType<DraftWindow>().First();
        suite.Check(draft.Compose.To.People is [var to] && to.Same(Dana) && draft.Compose.Draft!.Mode == ComposeMode.New, "New mail opens addressed to the person"); draft.Close(); await World.UntilAsync(() => !w.Desk.Windows.OfType<DraftWindow>().Any(), "the message to close");
        await w.IndexedAsync(); window.Press("People.Find"); await World.UntilAsync(() => main.Rows.Count > 0 && main.Rows.All(r => r.Header.From.Same(Dana)), "her mail");
        suite.Check(main.Rows.Count > 0, "Find mail lists messages from this person in the main window");
        window.Press("People.Meeting"); await World.UntilAsync(() => w.Desk.Windows.OfType<MeetingWindow>().FirstOrDefault()?.Ready == true, "the new meeting", 25);
        var meeting = w.Desk.Windows.OfType<MeetingWindow>().First();
        suite.Check(meeting.Required.People is [var guest] && guest.Same(Dana) && meeting.Mine, "New meeting opens with the person invited"); Dialog.Answer = (_, _) => 1; meeting.Close(); await ClosedAsync(meeting); Dialog.Answer = null;

        // Read-only: looking up people still works.
        w.Service.Faults.ReadOnly = true; const string locked = "This practice mailbox is read-only at the moment.";
        await Find("marcus", () => Shown(Marcus));
        suite.Check(window.Picked!.Person.Address.Same(Marcus) && new[] { "New", "Edit", "Delete", "Meeting" }.All(b => window.Named("People." + b) is { IsEnabled: false } x && Help(x) == locked) && window.Named("People.Mail").IsEnabled, "In a read-only mailbox people can be found and written to, but not changed", Help(window.Named("People.Edit")));
        suite.Check(Entry(Tools.Menu(main), "Menu.People").IsEnabled, "People stays available in a read-only mailbox");
        w.Service.Faults.ReadOnly = false; window.Close();
        suite.Check(World.Unhandled.Count == 0, "No unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
}
