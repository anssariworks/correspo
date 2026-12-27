using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;
using static Correspo.Verify.CalendarKit;

namespace Correspo.Verify;

/// <summary>Invitations with everything on them: files, options, rooms, drafts, answers and proposals, and forwarding.</summary>
sealed class CalendarInvites : IChecks
{
    public string Area => "Calendar invitations";
    public int Minimum => 55;
    public int Order => 602;
    public TimeSpan Limit => TimeSpan.FromMinutes(4);
    internal static void Save(FrameworkElement e, string file) => FoundationChecks.Save(FoundationChecks.Drawn(e, 2), file);
    internal static string Texts(DependencyObject from) => string.Join(" | ", World.All<TextBlock>(from).Where(t => t.IsVisible && t.Text.Length > 1).Select(t => t.Text));
    static Button Tool(MeetingWindow m, string id) => World.ById<Button>(m, "Event." + id);
    static bool Has(MeetingWindow m, string id) => World.All<Button>(m).Any(b => b.IsVisible && AutomationProperties.GetAutomationId(b) == "Event." + id);
    static List<string> Names(MeetingWindow m) => [.. m.Files.Items.Select(i => i.Name)];
    static void Flip(MeetingWindow m, string id) => World.Click(m.OptionsMenu().OfType<MenuItem>().First(i => AutomationProperties.GetAutomationId(i) == "Option." + id));
    internal static EventBlock? Find(CalendarView view, string title) => view.Pane.Shown.FirstOrDefault(b => b.Item.Event.Title == title);

    public async Task RunAsync(Suite suite)
    {
        MeetingForms.Quiet = true; string Shot(string name) => Path.Combine(suite.Evidence, name + ".png");
        await using var w = await World.OpenAsync(suite, "invites", prefs: p => p.Theme = "Light"); var view = await CalendarAsync(w);
        await using var nadia = await Colleague.SitAsync(suite, w, Nadia); int answer = 0; Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answer; var monday = NextMonday(view.Book.Today).AddDays(14); await GoAsync(view, monday);
        string folder = suite.Folder("given"); string File(string name, int size) { var path = Path.Combine(folder, name); System.IO.File.WriteAllBytes(path, [.. Enumerable.Range(0, size).Select(i => (byte)(i * 7))]); return path; }
        try
        {
            await FilesAsync(suite, w, view, nadia, monday, File, Shot); await OptionsAsync(suite, w, view, nadia, monday, Shot);
            await DraftsAsync(suite, w, view, monday.AddDays(2), v => answer = v, File, Shot); await PeopleAsync(suite, w, view, nadia, monday.AddDays(3), Shot);
        }
        finally { Dialog.Answer = null; ComposeView.Picked = null; AttachmentStrip.Launched = null; AttachmentStrip.SavePath = null; w.Service.Faults.Clear(); }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    static async Task FilesAsync(Suite suite, World w, CalendarView view, Colleague nadia, DateTime day, Func<string, int, string> file, Func<string, string> Shot)
    {
        var book = view.Book; const string title = "Exhibition plan"; string plan = file("Plan.pdf", 5000), list = file("List of works.xlsx", 42000), notes = file("Notes.txt", 12);
        var m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(10), day.AddHours(11))); m.TitleBox.Text = title; m.Required.Add([new("Nadia Khoury", Nadia)]); m.Optional.Add([new("Tom Ellery", Tom)]);
        suite.Check(!World.All<AttachmentStrip>(m).Any(s => s.IsVisible), "an event without files has no row for them"); ComposeView.Picked = () => [plan, list]; World.Click(Tool(m, "Attach")); await World.UntilAsync(() => m.Files.Items.Count == 2, "two files"); ComposeView.Picked = null;
        suite.Equal("Plan.pdf, List of works.xlsx", string.Join(", ", Names(m)), "the button attaches files, in their order");
        var dropped = new DataObject(DataFormats.FileDrop, new[] { notes }); await m.AttachAsync((string[])dropped.GetData(DataFormats.FileDrop)!); suite.Check(m.AllowDrop && Names(m).Count == 3 && m.Files.Items.All(i => i.Remove != null), "files can be dropped on the window, and each can be taken off again");
        suite.Check(m.Files.In(m).Bottom < World.ById<FrameworkElement>(m, "Event.Body").In(m).Top && m.Files.In(m).Height > 40, "the files stand above the description, in full, however long the form is");
        System.IO.File.Delete(plan); suite.Equal(5000, (await m.Files.Items[0].Bytes(default)).Length, "a file stays attached when the original goes away");
        m.Files.Items[2].Remove!(); await World.SettleAsync(60); suite.Equal(2, m.Files.Items.Count, "a file taken off is gone"); await World.ShotAsync(m, Shot("event-files-light")); await Frames.ThemeAsync(w, "Dark"); await World.SettleAsync(150); await World.ShotAsync(m, Shot("event-files-dark")); await Frames.ThemeAsync(w, "Light");
        World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view); var mine = Block(view, title).Item.Event;
        suite.Check(mine.HasFiles && Block(view, title).Spoken.Contains("Has files"), "the calendar shows that the event has files"); suite.Equal(0, Directory.GetDirectories(Path.Combine(book.Work.Root, "events")).Length, "nothing of it is left on this PC once it is sent");
        var row = await RowAsync(nadia.Desk, Nadia, "the invitation", h => h.Subject == title); suite.Equal("Plan.pdf, List of works.xlsx", string.Join(", ", row.Header.AttachmentNames), "the invitation brings the files");
        var theirs = (await nadia.Calendar.EventByUidAsync(Nadia, mine.Uid, null, default))!; var hers = await EditorAsync(nadia.Desk, () => MeetingWindow.Open(nadia.Stage, theirs, SeriesScope.WholeSeries)); await World.UntilAsync(() => hers.Files.Items.Count == 2, "her files");
        suite.Check(hers.Files.Items.All(i => i.Remove == null) && !Has(hers, "Attach"), "an attendee sees the files and can't change them"); string? opened = null; AttachmentStrip.Launched = p => opened = p; await hers.Files.OpenAsync(hers.Files.Items[0]); suite.Check(opened != null && new FileInfo(opened).Length == 5000, "opens one"); AttachmentStrip.Launched = null;
        string saved = Path.Combine(suite.Folder("saved"), "Mine.pdf"); AttachmentStrip.SavePath = _ => saved; await hers.Files.SaveAsync(hers.Files.Items[0]); AttachmentStrip.SavePath = null; suite.Equal(5000L, new FileInfo(saved).Length, "and saves one"); await World.ShotAsync(hers, Shot("event-attendee-light")); hers.Close(); await ClosedAsync(nadia.Desk, hers);

        int mails = Mails(w, Nadia, "Updated: " + title); m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, mine)); await World.UntilAsync(() => m.Files.Items.Count == 2, "the files again"); m.ReminderBox.SelectedIndex = 2; await World.SettleAsync(40);
        World.Click(m.SendButton); await ClosedAsync(w.Desk, m); suite.Check(Mails(w, Nadia, "Updated: " + title) == mails && (await book.Provider!.EventFilesAsync(mine, default)).Count == 2, "a change of one's own reminder tells nobody and leaves the files");
        m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, mine)); await World.UntilAsync(() => m.Files.Items.Count == 2, "the files again"); m.Files.Items[0].Remove!(); await m.AttachAsync([notes]); World.Click(m.SendButton); await ClosedAsync(w.Desk, m);
        theirs = (await nadia.Calendar.EventByUidAsync(Nadia, mine.Uid, null, default))!; suite.Equal("List of works.xlsx, Notes.txt", string.Join(", ", (await nadia.Calendar.EventFilesAsync(theirs, default)).Select(f => f.Name)), "files added and taken away reach the attendee"); suite.Equal(mails + 1, Mails(w, Nadia, "Updated: " + title), "in one update");
    }

    static async Task OptionsAsync(Suite suite, World w, CalendarView view, Colleague nadia, DateTime day, Func<string, string> Shot)
    {
        var book = view.Book; const string title = "Salary review"; var m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(13), day.AddHours(14))); m.TitleBox.Text = title;
        suite.Check(m.NotesText == "" && !m.Rooms.IsVisible, "a plain event says nothing about options and has no row for rooms"); m.Required.Add([new("Nadia Khoury", Nadia), new("Priya Raman", Priya)]); World.Click(Tool(m, "ShowRooms")); m.Rooms.Add([new("Dana Whitfield", Dana)]); await World.SettleAsync(60);
        World.Click(Tool(m, "Options")); await World.UntilAsync(() => PresentationSource.CurrentSources.OfType<PresentationSource>().Any(s => s.RootVisual != null && World.All<MenuItem>(s.RootVisual).Any(i => i.Header as string == "Hide attendee list")), "the options"); var menu = PresentationSource.CurrentSources.OfType<PresentationSource>().Where(s => s.RootVisual != null).SelectMany(s => World.All<MenuItem>(s.RootVisual)).Select(i => ItemsControl.ItemsControlFromItemContainer(i)).OfType<ContextMenu>().First();
        suite.Equal("Request responses, Allow new time proposals, Hide attendee list, Category", string.Join(", ", menu.Items.OfType<MenuItem>().Select(i => i.Header)), "the options of a meeting stand in one menu"); await World.SettleAsync(120); Save(menu, Shot("options-light")); menu.IsOpen = false;
        suite.Check(m.OptionsMenu().OfType<MenuItem>().Take(3).Select(i => i.IsChecked).SequenceEqual([true, true, false]), "answers and proposals are on and the list is open until the organiser says otherwise"); Flip(m, "Responses"); Flip(m, "Proposals"); Flip(m, "Hide");
        World.Click(m.OptionsMenu().OfType<MenuItem>().Last().Items.OfType<MenuItem>().First(i => i.Header as string == "Blue category")); await World.SettleAsync(80);
        suite.Equal("The attendee list is hidden. Each person sees only you and themselves. No responses are asked for. New times can't be proposed.", m.NotesText, "the window says in words what is different"); suite.Check(Texts(m).Contains("Blue category"), "and shows the category"); await World.ShotAsync(m, Shot("event-options-light"));
        await Frames.ThemeAsync(w, "Dark"); await World.SettleAsync(150); await World.ShotAsync(m, Shot("event-options-dark")); await Frames.ThemeAsync(w, "Light"); World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view);
        var mine = (await book.Provider!.EventByUidAsync(Sam, Block(view, title).Item.Event.Uid, null, default))!; suite.Check(mine is { HideAttendees: true, RequestResponses: false, AllowProposals: false, Attendees.Count: 3 } && mine.Attendees.Single(a => a.Address.Same(Dana)).Resource && mine.Categories.Single() == "Blue category", "all of it is stored, and the room counts as a room");
        suite.Check(World.All<Border>(Block(view, title)).Any(b => b.ToolTip as string == "Blue category"), "the category shows on the event");
        var bar = await nadia.Stage.ShowAsync(await RowAsync(nadia.Desk, Nadia, "the invitation", h => h.Subject == title)); suite.Check(!CalendarKit.Has(bar, "Propose new time") && CalendarKit.Has(bar, "Accept") && Texts(bar).Contains("The organiser doesn't ask for an answer."), "her bar offers no other time and says that no answer is needed", Texts(bar));
        suite.Equal("Don't send a response", MeetingBar.Choices(ResponseStatus.Accepted, false, _ => { }).OfType<MenuItem>().First().Header as string, "and the quiet answer comes first");
        var hers = (await nadia.Calendar.EventByUidAsync(Nadia, mine.Uid, null, default))!; suite.Equal(Nadia, string.Join(" ", hers.Attendees.Select(a => a.Address.Address)), "she sees nobody else on the list");
        var form = await EditorAsync(nadia.Desk, () => MeetingWindow.Open(nadia.Stage, hers, SeriesScope.WholeSeries));
        suite.Check(!Has(form, "Propose") && !Has(form, "SaveDraft") && !World.All<TextBox>(form.Form).Any(t => t.IsVisible && !t.IsReadOnly && Ancestor(t)) && string.Join(" ", form.OptionsMenu().OfType<MenuItem>().Select(i => i.Header)) == "Category", "in her window only what is her own can be changed", string.Join(" ", form.OptionsMenu().OfType<MenuItem>().Select(i => i.Header)));
        World.Click(form.OptionsMenu().OfType<MenuItem>().Last().Items.OfType<MenuItem>().First(i => i.Header as string == "Red category")); form.PrivateBox.IsChecked = true; form.ReminderBox.SelectedIndex = 3; form.ShowAsBox.SelectedIndex = (int)BusyStatus.OutOfOffice; await World.SettleAsync(60); suite.Check(await form.SaveAsync(), "and saving it works"); await ClosedAsync(nadia.Desk, form);
        hers = (await nadia.Calendar.EventByUidAsync(Nadia, mine.Uid, null, default))!; suite.Equal(("Red category", 10, BusyStatus.OutOfOffice), (string.Join(" ", hers.Categories), hers.ReminderMinutes, hers.ShowAs), "category, reminder and show as are kept");
        static bool Ancestor(DependencyObject t) { for (var p = t; p != null; p = System.Windows.Media.VisualTreeHelper.GetParent(p)) if (p is ComboBox) return false; return true; }
    }

    static async Task DraftsAsync(Suite suite, World w, CalendarView view, DateTime day, Action<int> answer, Func<string, int, string> file, Func<string, string> Shot)
    {
        var book = view.Book; const string title = "Founders' dinner"; Task<MeetingWindow> Fresh() => EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(11), day.AddHours(12.5)));
        var m = await Fresh(); int asked = Dialog.Asked.Count; m.Close(); await ClosedAsync(w.Desk, m); suite.Equal(asked, Dialog.Asked.Count, "an event in which nothing was entered closes without a question");
        m = await Fresh(); m.TitleBox.Text = title; m.Required.Add([new("Nadia Khoury", Nadia)]); m.Optional.Input.Text = "somebody"; await m.AttachAsync([file("Menu.pdf", 700)]); await m.Editor!.InsertHtmlAsync("<p>Dress code to follow.</p>"); await World.SettleAsync(300); answer(0); m.Close(); await ClosedAsync(w.Desk, m); suite.Check(Dialog.Asked[^1].StartsWith("Save this as a draft?"), "closing an invitation that wasn't sent asks about a draft", Dialog.Asked[^1]);
        await LoadedAsync(view); var draft = Find(view, title); suite.Check(draft != null && draft.TitleText == "Draft: " + title && draft.Spoken.Contains("Draft, not sent to anyone") && Mails(w, Nadia, title) == 0 && !(await book.Provider!.EventsAsync(Sam, book.Work.Now, book.Work.Now.AddDays(60), default)).Any(e => e.Title == title), "the draft stands on its day, marked as one, and nobody was invited");
        suite.Check(view.DraftRows.Children.Count == 1 && Texts(view.DraftRows).Contains(title), "it is also listed at the side, whatever day is on screen"); await World.ShotAsync(w.Main, Shot("draft-light")); await Frames.ThemeAsync(w, "Dark"); await LoadedAsync(view); await World.ShotAsync(w.Main, Shot("draft-dark")); await Frames.ThemeAsync(w, "Light"); await LoadedAsync(view);
        suite.Check(!(await book.LoadAsync(day, day.AddDays(1), book.ShownAccounts, default)).Items.Any(i => i.Event.Title == title), "a draft doesn't take up anybody's time");
        suite.Check(UnsavedEvent.All(book.Work).Count == 0 && UnsavedEvent.All(book.Work, true).Single().Event is { Added.Count: 1, Optional: "somebody" }, "it is kept on this PC with its file and with what isn't a person yet");
        m = await EditorAsync(w.Desk, () => World.Click((Button)view.DraftRows.Children[0])); suite.Check(m.TitleBox.Text == title && m.Required.People.Count == 1 && m.Optional.Unresolved == "somebody" && m.Files.Items.Count == 1 && (await m.Editor!.HtmlAsync()).Contains("Dress code") && !m.Dirty && m.StateText.StartsWith("Draft") && m.Bars.Children.Count == 0, "it opens again with everything in it", $"{m.TitleBox.Text} {m.Optional.Unresolved} {m.StateText}");
        suite.Check(ReferenceEquals(m, MeetingWindow.Open(w.Main, book.Drafts[0].Event.Now, SeriesScope.WholeSeries, book.Drafts[0].Event, book.Drafts[0].Id, true)), "asked for twice, it is the same window"); m.TitleBox.Text = title + ", changed"; await World.SettleAsync(40); World.Click(Tool(m, "SaveDraft")); await World.UntilAsync(() => !m.Dirty, "the draft to be saved"); suite.Check(m.IsVisible && m.StateText == "Draft saved" && book.Drafts[0].Event.Now.Title.EndsWith("changed"), "the button saves it and leaves it open"); await World.ShotAsync(m, Shot("event-draft-light"));
        m.TitleBox.Text = "Not this"; await World.SettleAsync(40); answer(1); m.Close(); await ClosedAsync(w.Desk, m); suite.Equal(title + ", changed", book.Drafts.Single().Event.Now.Title, "discarding later changes keeps the draft as it was");
        await LoadedAsync(view); var item = Block(view, title + ", changed").Item; suite.Check(await book.MoveAsync(w.Main, item, item.Start.AddHours(1), item.End.AddHours(1)) && Mails(w, Nadia, title) == 0, "a draft can be dragged to another time without a word to anyone"); await LoadedAsync(view); suite.Equal(item.Start.AddHours(1), Block(view, title + ", changed").Item.Start, "and stands there");
        suite.Equal("Open, Discard draft…", string.Join(", ", view.EventMenu(item).OfType<MenuItem>().Select(i => i.Header)), "its menu has only what makes sense for a draft");
        m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, item.Event)); m.Optional.Set([], ""); await World.SettleAsync(40); World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view);
        suite.Check(book.Drafts.Count == 0 && view.DraftRows.Children.Count == 0 && Mails(w, Nadia, title + ", changed", "REQUEST") == 1 && Block(view, title + ", changed").Item.Event.HasFiles && !Directory.EnumerateFileSystemEntries(Path.Combine(book.Work.Root, "events")).Any(), "sent, it is a meeting with its file, and the draft is gone");
        m = await Fresh(); m.TitleBox.Text = "Thrown away"; m.Required.Add([new("Nadia Khoury", Nadia)]); await World.SettleAsync(40); m.Press(Key.S, ModifierKeys.Control); await World.UntilAsync(() => book.Drafts.Count == 1 && !m.Dirty, "the draft"); suite.Check(Mails(w, Nadia, "Thrown away") == 0 && m.IsVisible, "Ctrl+S on an invitation keeps it and sends nothing");
        answer(0); suite.Check(await book.DeleteAsync(w.Main, view.Book.Lay(await book.FetchAsync(day, day.AddDays(1), book.ShownAccounts, default), true).First(i => i.Event.Title == "Thrown away").Event) && Dialog.Asked[^1].StartsWith("Discard this draft?") && book.Drafts.Count == 0, "a draft is discarded after a question"); await ClosedAsync(w.Desk, m);
    }

    static async Task PeopleAsync(Suite suite, World w, CalendarView view, Colleague nadia, DateTime day, Func<string, string> Shot)
    {
        var book = view.Book; const string title = "Lighting test"; var m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(11), day.AddHours(12))); m.TitleBox.Text = title; m.Required.Add([new("Nadia Khoury", Nadia), new("Priya Raman", Priya)]); World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view);
        var mine = Block(view, title).Item.Event; var other = new DateTimeOffset(mine.Start.AddHours(3).Ticks, mine.Start.Offset); await nadia.Calendar.RespondAsync(Nadia, mine.Uid, null, ResponseStatus.Tentative, null, true, (other, other.AddHours(1)), default); await LoadedAsync(view);
        m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, mine)); var texts = Texts(m.Responses); suite.Check(texts.Contains("1 tentative, 1 not answered") && texts.Contains("Nadia Khoury") && texts.Contains("Tentatively accepted, ") && texts.Contains("Proposes ") && texts.Contains("Not answered"), "the organiser sees how many answered, who, when, and the time somebody proposes", texts); await World.ShotAsync(m, Shot("event-responses-light"));
        await Frames.ThemeAsync(w, "Dark"); await World.SettleAsync(150); await World.ShotAsync(m, Shot("event-responses-dark")); await Frames.ThemeAsync(w, "Light");
        World.Click(Tool(m, "UseTime")); await World.SettleAsync(80); suite.Check(m.StartTime.Value == CalendarTime.In(other, book.Zone).TimeOfDay && m.Dirty && Texts(m.Responses).Contains("Send the update to move the meeting."), "using that time fills it in", m.StartTime.Value.ToString()); World.Click(m.SendButton); await ClosedAsync(w.Desk, m);
        suite.Equal(other, (await nadia.Calendar.EventByUidAsync(Nadia, mine.Uid, null, default))!.Start, "and the update moves the meeting for everyone");

        // She forwards it, and the organiser hears of it.
        var hers = (await nadia.Calendar.EventByUidAsync(Nadia, mine.Uid, null, default))!; var form = await EditorAsync(nadia.Desk, () => MeetingWindow.Open(nadia.Stage, hers, SeriesScope.WholeSeries));
        await WithAsync<ForwardDialog>(() => World.Click(Tool(form, "Forward")), async d => { CalendarKit.Press(d, "Forward"); await World.SettleAsync(150); suite.Check(d.IsVisible && d.ErrorText == "Add at least one person.", "forwarding needs somebody to go to", d.ErrorText); d.To.Add([new("Tom Ellery", Tom)]); suite.Equal("", d.ErrorText, "and says so only until there is somebody"); d.Comment.Text = "You know the lamps."; await World.SettleAsync(200); await World.ShotAsync(d, Shot("dialog-forward")); CalendarKit.Press(d, "Forward"); });
        await World.UntilAsync(() => Mails(w, Tom, "FW: " + title) == 1, "the forwarded invitation"); suite.Check((await book.Provider!.EventByUidAsync(Sam, mine.Uid, null, default))!.Attendees.Any(a => a.Address.Same(Tom)) && Mails(w, Sam, "Meeting forward notification: " + title) == 1, "a forwarded invitation puts the new person on the organiser's list and tells the organiser");
        World.Click(form.MoreMenu().OfType<MenuItem>().First()); await World.UntilAsync(() => nadia.Desk.Windows.OfType<DraftWindow>().Any(d => d.Compose?.Ready == true), "a message"); var write = nadia.Desk.Windows.OfType<DraftWindow>().First(); await World.SettleAsync(200); var written = (await nadia.Desk.Work.Drafts.AllAsync(default)).First();
        suite.Check(written.Subject == title && written.To.Select(p => p.Address).ToHashSet().SetEquals([Sam, Priya]), "a message to everyone in the meeting starts with the right people and its title", string.Join(" ", written.To.Select(p => p.Address)) + " " + written.Subject); await write.CloseAsync(true); form.Close(); await ClosedAsync(nadia.Desk, form);

        // The organiser invites one more from the open window, and saving that window keeps them.
        await LoadedAsync(view); m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, mine)); await WithAsync<ForwardDialog>(() => World.Click(Tool(m, "Forward")), async d => { d.To.Add([new("Dana Whitfield", Dana)]); await World.SettleAsync(100); CalendarKit.Press(d, "Forward"); }); await World.UntilAsync(() => m.Required.People.Any(p => p.Same(Dana)), "the new person in the window");
        suite.Check(!m.Dirty, "somebody invited that way isn't a change that waits to be sent"); m.PlaceBox.Text = "Hall 2"; await World.SettleAsync(40); World.Click(m.SendButton); await ClosedAsync(w.Desk, m); var all = (await book.Provider!.EventByUidAsync(Sam, mine.Uid, null, default))!; suite.Check(all.Attendees.Count == 4 && all.Location == "Hall 2", "and stays invited when the window is sent", all.Attendees.Count.ToString());
        await LoadedAsync(view); var items = view.EventMenu(Block(view, title).Item).OfType<MenuItem>().Select(i => i.Header as string).ToList(); suite.Check(items.Contains("Forward…") && items.Contains("Message all attendees") && items.Contains("Category"), "the event's menu offers the same", string.Join(", ", items));
    }
}
