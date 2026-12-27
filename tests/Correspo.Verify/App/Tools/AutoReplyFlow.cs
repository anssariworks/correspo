using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;
using static Correspo.Verify.ToolBench;

namespace Correspo.Verify;

/// <summary>Automatic replies set on their page of the preferences, then judged by what the senders receive.</summary>
sealed class AutoReplyFlow : IChecks
{
    public string Area => "Tools automatic replies";
    public int Minimum => 50;
    public TimeSpan Limit => TimeSpan.FromMinutes(6);

    static void Set((DatePicker Day, ComboBox Time) box, DateTime value) { box.Day.SelectedDate = value.Date; box.Time.Text = value.ToString("t", CultureInfo.CurrentCulture); }
    static async Task Ready(AutoReplyPage page, int which) { await World.UntilAsync(() => page.EditorReady(which), "the reply text", 25); await World.SettleAsync(100); }
    /// <summary>Starts something that should show the page, and returns it with its window once the mailbox has answered.</summary>
    static async Task<(PreferencesWindow Window, AutoReplyPage Page)> ShownAsync(Action start)
    {
        var window = await OpenAsync<PreferencesWindow>(start);
        await World.UntilAsync(() => window.Replies != null, "the page of automatic replies"); await window.Replies!.Ready; await World.SettleAsync(100);
        return (window, window.Replies);
    }
    static bool Pending(PreferencesWindow window) => World.ById<TextBlock>(window, "Replies.Pending").IsVisible;
    /// <summary>The page in light and dark, then at the largest text size in the smallest window. The colours are the window's own draft, which is put back.</summary>
    static async Task ShotsAsync(World w, Suite suite, PreferencesWindow window, string name)
    {
        void None(List<string> bad, string id) => suite.Check(bad.Count == 0, id, string.Join("; ", bad));
        foreach (var theme in new[] { "Light", "Dark" }) { window.Draft.Theme = theme; w.Desk.Restyle(); await World.ShotAsync(window, Path.Combine(suite.Evidence, $"{name}-{theme.ToLowerInvariant()}.png")); }
        None(Clipped(window), name + ": nothing is cut off at the normal size");
        None(Nameless(window), name + ": every control has a spoken name");
        window.Draft.Theme = "Light"; w.Desk.Restyle();
        double width = window.Width, height = window.Height;
        FrameWindow.ForcedTextScale = 2; window.Rescale();
        try
        {
            window.Width = window.MinWidth; window.Height = Math.Max(window.MinHeight, SystemParameters.WorkArea.Height * .8);
            await World.ShotAsync(window, Path.Combine(suite.Evidence, name + "-large-text.png"));
            None(Clipped(window), name + ": nothing is cut off at 200% text in a small window");
            window.Height = window.MinHeight; await World.SettleAsync(250); await World.ShotAsync(window, Path.Combine(suite.Evidence, name + "-large-text-low.png"));
            {
                // The settings above the text have to scroll here. At rest the switch is whole, no setting is cut through, and a line says that more is beneath.
                var page = window.Replies!; var view = page.Settings; double end = view.ViewportHeight;
                Rect At(FrameworkElement e) => e.TransformToAncestor(view).TransformBounds(new(0, 0, e.ActualWidth, e.ActualHeight));
                var parts = new (string Name, FrameworkElement Part)[] { ("Account", page.AccountBox), ("the sentence", World.ById<TextBlock>(window, "Replies.Statement")), ("the switch", page.Mode), ("the two texts", page.Side) }.Where(p => p.Part.IsVisible).ToList();
                var through = parts.Where(p => At(p.Part) is var at && at.Top < end - 0.5 && at.Bottom > end + 0.5).Select(p => p.Name).ToList(); var mode = At(page.Mode);
                bool more = view.ScrollableHeight > 0.5, line = World.ById<Border>(window, "Replies.Cut").IsVisible;
                suite.Check(through.Count == 0 && mode.Top >= 0 && mode.Bottom <= end + 0.5 && more == line, name + ": in the lowest window at 200% text the Off, On, Scheduled switch is whole above the text, no setting is cut through, and a line shows where more is beneath",
                    $"view {end:0} of {view.ExtentHeight:0}, switch {mode.Top:0}-{mode.Bottom:0}, cut through: {string.Join(", ", through)}, more beneath {more}, line {line}, the line about saving shown {World.ById<TextBlock>(window, "Replies.Reach").IsVisible}, text {page.EditorOf(page.Side.Selected)?.ActualHeight:0}");
            }
            var text = window.Replies!.EditorOf(window.Replies.Side.Selected)!;
            suite.Check(text.ActualHeight >= 100, name + ": the text keeps a height worth typing in when the window is as low as it goes", $"{text.ActualHeight:0}");
        }
        finally { FrameWindow.ForcedTextScale = null; window.Rescale(); window.Width = width; window.Height = height; }
        await World.SettleAsync(80);
    }

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "replies", prefs: p => p.Theme = "Light");
        var main = w.Main; var replies = (IAutomaticReplies)w.Desk.Work.Provider; var said = new List<string>(); w.Desk.Noticed += n => said.Add(n.Text);
        async Task<AutomaticReplies> Stored() => await replies.AutomaticRepliesAsync(Sam, default);
        List<string> Answers(string who) => w.Service.Inspect(who).Where(i => i.Folder.Kind == FolderKind.Inbox && Parse(i).Subject?.StartsWith("Automatic reply:") == true).Select(i => Parse(i) is var m ? (m.TextBody ?? "") + (m.HtmlBody ?? "") : "").ToList();
        // The indicator lives in the lead's status bar later. Here it has a small window of its own.
        var indicator = Tools.Indicator(main); var holder = new Window { Content = indicator, Width = 260, Height = 80, ShowActivated = false, ShowInTaskbar = false, Left = 0, Top = 0 }; holder.Show();
        // Save changes stores the replies in the mailbox and closes the preferences.
        async Task Save(PreferencesWindow window) { said.Clear(); World.Click(window.SaveButton); await ClosedAsync(window); await World.UntilAsync(() => said.Count > 0, "saving: " + window.MessageText); await World.SettleAsync(100); }
        async Task Refused(PreferencesWindow window) { World.Click(window.SaveButton); await World.SettleAsync(200); }
        async Task Cancel(PreferencesWindow window) { World.Click(World.ById<Button>(window, "Preferences.Cancel")); window.Close(); await ClosedAsync(window); }

        suite.Equal(null, await Tools.ActiveAsync(w.Desk), "Nothing is reported while replies are off");
        var (window, page) = await ShownAsync(() => Entry(Tools.Menu(main), "Menu.AutomaticReplies").Pick());
        await Ready(page, 0);
        suite.Equal("Automatic replies are off.", page.StatementText, "The page first says what is active now");
        suite.Check(!page.Dirty && !Pending(window), "Nothing waits to be saved before a change");
        suite.Check(window.Page == Preferences.Replies && World.ById<TextBlock>(window, "Preferences.Heading").Text == "Automatic replies" && window.Pages.Contains(Preferences.Replies), "The More menu entry opens the preferences on the page of automatic replies", window.Page);

        // Scheduled from two hours ahead for a day.
        Pick(page.Mode, 2); await World.SettleAsync(120);
        var now = w.Desk.Work.Now.LocalDateTime; var start = now.Date.AddHours(now.Hour + 2); var end = start.AddDays(1);
        Set(page.Start, end); Set(page.End, start); await Refused(window);
        suite.Check(page.ProblemText == "The end must be later than the start." && window.MessageText == page.ProblemText && window.IsVisible, "An end before the start is refused where the window reports problems", page.ProblemText);
        page.End.Time.Text = "soon"; await Refused(window);
        suite.Check(page.ProblemText.StartsWith("Enter an end date and a time"), "A time that can't be read is refused", page.ProblemText);
        Set(page.Start, start.AddDays(-9)); Set(page.End, start.AddDays(-8)); await Refused(window);
        suite.Equal("The end has already passed. Choose a later one.", page.ProblemText, "A schedule in the past is refused");
        suite.Equal(AutoReplyMode.Off, (await Stored()).Mode, "None of these reached the mailbox");
        Set(page.Start, start); Set(page.End, end);
        suite.Equal("", window.MessageText, "The refusal goes once the schedule is put right");
        await TypeAsync(page.EditorOf(0)!, "Inside text: I am on leave, ask Priya.");
        Pick(page.Side, 1); await Ready(page, 1); await TypeAsync(page.EditorOf(1)!, "Outside text: I am away and will answer when I return.");
        suite.Equal("Automatic replies are off.", page.StatementText, "While editing, the sentence still describes what the mailbox does");
        suite.Check(page.Dirty && Pending(window), "A change that isn't saved yet is said on the page");
        await ShotsAsync(w, suite, window, "replies");
        await Save(window); var stored = await Stored();
        suite.Check(stored.Mode == AutoReplyMode.Scheduled && stored.Start == new DateTimeOffset(start) && stored.End == new DateTimeOffset(end) && stored.InternalHtml.Contains("Inside text") && stored.ExternalHtml.Contains("Outside text"), "The mailbox holds the schedule and both texts", stored.ToString());
        suite.Check(said.Contains("Automatic replies saved") && Preferences.Current(w.Desk) == null, "Save changes stores them, says so in the main window and closes the preferences", string.Join(" | ", said));
        (window, page) = await ShownAsync(() => Tools.AutomaticReplies(main));
        suite.Check(page.StatementText.StartsWith("Automatic replies are scheduled from"), "The sentence says it is scheduled, not on", page.StatementText);
        suite.Check(await Tools.ActiveAsync(w.Desk) == null && !indicator.IsVisible, "Before the start nothing is reported as active");
        await Ready(page, 0); await World.SettleAsync(200);
        suite.Check(!page.Dirty && !Pending(window) && page.Mode.Selected == 2 && page.Start.Day.IsVisible, "Showing a stored schedule isn't taken for a change");
        // A question nobody answers would wait for ever, so one that should not come is refused and counted.
        Dialog.Asked.Clear(); Dialog.Answer = (_, _) => -1; await Cancel(window); Dialog.Answer = null;
        suite.Equal(0, Dialog.Asked.Count, "Closing without a change asks nothing");

        await w.SendAsync(Tom, Sam, "Before the start"); await w.SendAsync(Dana, Sam, "Before the start");
        suite.Check(Answers(Tom).Count == 0 && Answers(Dana).Count == 0, "Nobody gets a reply before the start");
        await w.PassAsync(start.AddMinutes(5) - w.Desk.Work.Now.LocalDateTime);
        await w.SendAsync(Tom, Sam, "First question"); await w.SendAsync(Tom, Sam, "Second question"); await w.SendAsync(Dana, Sam, "Outside question"); await w.SendAsync(Dana, Sam, "Another outside question");
        suite.Check(Answers(Tom) is [var a] && a.Contains("Inside text") && !a.Contains("Outside text"), "A colleague gets one reply with the inside text", $"{Answers(Tom).Count}");
        suite.Check(Answers(Dana) is [var b] && b.Contains("Outside text") && !b.Contains("Inside text"), "Someone outside gets one reply with the outside text", $"{Answers(Dana).Count}");
        await World.UntilAsync(() => indicator.IsVisible, "the indicator", 40);
        string? active = await Tools.ActiveAsync(w.Desk);
        suite.Check(active?.StartsWith("Automatic replies are on for Northline Reporting until ") == true && Help(World.All<Button>(indicator).First()) == active, "The indicator appears with the account and the end", active);

        // New wording must not answer the same people again.
        (window, page) = await ShownAsync(() => World.Click(World.All<Button>(indicator).First())); await Ready(page, 0);
        suite.Check(page.StatementText.StartsWith("Automatic replies are on until "), "During the schedule the page says replies are on", page.StatementText);
        await TypeAsync(page.EditorOf(0)!, "Inside text, corrected."); await Save(window);
        stored = await Stored(); suite.Check(stored.InternalHtml.Contains("corrected") && stored.Start == new DateTimeOffset(start) && stored.ExternalHtml.Contains("Outside text"), "Correcting one text keeps the schedule and the other text");
        await w.SendAsync(Tom, Sam, "Third question"); await w.SendAsync(Priya, Sam, "A colleague's question");
        suite.Check(Answers(Tom).Count == 1 && Answers(Priya) is [var c] && c.Contains("corrected"), "Tom isn't answered twice, and the next colleague gets the new text");

        // Unsaved work.
        (window, page) = await ShownAsync(() => Tools.AutomaticReplies(main)); await Ready(page, 0);
        await TypeAsync(page.EditorOf(0)!, "Not saved yet."); Dialog.Asked.Clear(); Dialog.Answer = (_, _) => -1; window.Close(); await World.SettleAsync(100);
        suite.Check(window.IsVisible && page.Dirty && Dialog.Asked is [var q] && q.StartsWith("Discard your changes?"), "Closing with unsaved words asks first", string.Join(" | ", Dialog.Asked));
        // The mailbox is about to close or change under the window.
        Dialog.Asked.Clear(); bool stays = !await Preferences.SettleAsync(w.Desk);
        suite.Check(stays && page.Dirty && Dialog.Asked is [var q2] && q2.StartsWith("Save your changes?"), "Letting the mailbox go with unsaved words asks too, and Cancel keeps everything", string.Join(" | ", Dialog.Asked));
        Dialog.Answer = (_, _) => 1; bool goes = await Preferences.SettleAsync(w.Desk);
        suite.Check(goes && !page.Dirty && !(await Stored()).InternalHtml.Contains("Not saved yet"), "Don't save lets it go and leaves the mailbox as it was");
        await TypeAsync(page.EditorOf(0)!, "Saved on the way out."); Dialog.Answer = (_, _) => 0; goes = await Preferences.SettleAsync(w.Desk);
        suite.Check(goes && !page.Dirty && (await Stored()).InternalHtml.Contains("Saved on the way out"), "Save there stores the words before the mailbox goes");
        await TypeAsync(page.EditorOf(0)!, "Thrown away."); Dialog.Asked.Clear(); window.Close(); await ClosedAsync(window); Dialog.Answer = null;
        suite.Check(Dialog.Asked.Count == 1 && !(await Stored()).InternalHtml.Contains("Thrown away"), "Discard closes and leaves the mailbox as it was");

        await w.PassAsync(end.AddMinutes(1) - w.Desk.Work.Now.LocalDateTime);
        await w.SendAsync(Marcus, Sam, "After the end"); await w.SendAsync(Nadia, Sam, "After the end");
        suite.Check(Answers(Marcus).Count == 0 && Answers(Nadia).Count == 0, "Nobody gets a reply after the end");
        await World.UntilAsync(() => !indicator.IsVisible, "the indicator to go", 40);
        suite.Check(await Tools.ActiveAsync(w.Desk) == null, "The indicator disappears with the end");

        // On, for contacts only.
        (window, page) = await ShownAsync(() => Tools.AutomaticReplies(main)); await Ready(page, 0);
        suite.Equal("Automatic replies are off.", page.StatementText, "After the end the page says replies are off");
        Pick(page.Mode, 1); Pick(page.Side, 1); await Ready(page, 1);
        page.Audience.SelectedIndex = 1; await Save(window);
        suite.Check((await Stored()) is { Mode: AutoReplyMode.On, Audience: ExternalAudience.Contacts, Start: null, End: null }, "On until turned off is stored with contacts only", (await Stored()).ToString());
        (window, page) = await ShownAsync(() => Tools.AutomaticReplies(main)); await Ready(page, 0);
        suite.Equal("Automatic replies are on until you turn them off.", page.StatementText, "The sentence says they stay on");
        suite.Check(page.ReachText.Contains("only your contacts"), "It also says who gets one", page.ReachText);
        var contacts = await ((IDirectory)w.Desk.Work.Provider).ContactsAsync(Sam, default);
        string stranger = w.Service.AccountIds.First(id => !id.EndsWith("northline.example") && !contacts.Any(p => p.Address.Same(id)) && id != "sam@haddad.example"); string known = contacts.First(p => w.Service.AccountIds.Contains(p.Address.Address) && p.Address.Domain != "northline.example").Address.Address;
        int k = Answers(known).Count, s = Answers(stranger).Count;
        await w.SendAsync(known, Sam, "From a contact"); await w.SendAsync(stranger, Sam, "From a stranger");
        suite.Check(Answers(known).Count == k + 1 && Answers(stranger).Count == s, "A contact gets a reply and a stranger doesn't", $"{known}: {Answers(known).Count - k}, {stranger}: {Answers(stranger).Count - s}");
        Pick(page.Side, 1); await Ready(page, 1); page.Audience.SelectedIndex = 2; await World.SettleAsync(150);
        suite.Check(page.EditorOf(1)!.Visibility != Visibility.Visible && window.Text().Contains("get no automatic reply"), "With nobody outside chosen, the outside text gives way to an explanation");
        suite.Check(page.Dirty && Pending(window) && page.StatementText == "Automatic replies are on until you turn them off.", "A new change waits to be saved, and the sentence keeps to the mailbox");
        await World.ShotAsync(window, Path.Combine(suite.Evidence, "replies-nobody-light.png"));
        Pick(page.Side, 0); await World.SettleAsync(100); await TypeAsync(page.EditorOf(0)!, " "); await Refused(window);
        suite.Check(page.ProblemText == "Write a reply first. An empty one is never sent." && window.IsVisible && window.Page == Preferences.Replies, "Turning on replies without any text is refused", page.ProblemText);
        w.Service.Faults.Offline = true; await TypeAsync(page.EditorOf(0)!, "Kept while offline."); said.Clear(); World.Click(window.SaveButton); await World.UntilAsync(() => said.Count > 0, "the refusal"); await World.SettleAsync(100);
        suite.Check(page.Dirty && window.IsVisible && said[0] == "The automatic replies were not saved. The practice mailbox is offline." && window.MessageText == said[0], "A refused save keeps the window, the words and says why", said[0]);
        w.Service.Faults.Offline = false; await World.SettleAsync(150);
        Pick(page.Mode, 0); await Save(window); suite.Check((await Stored()) is { Mode: AutoReplyMode.Off } off && off.InternalHtml.Contains("Kept while offline"), "Turning replies off keeps the text for next time");
        holder.Close();

        w.Service.Faults.ReadOnly = true; var entry = Entry(Tools.Menu(main), "Menu.AutomaticReplies");
        (window, page) = await ShownAsync(() => Tools.AutomaticReplies(main));
        suite.Check(!entry.IsEnabled && Help(entry) == "This practice mailbox is read-only at the moment.", "A read-only mailbox keeps the menu entry off and says why", Help(entry));
        suite.Check(page.WhyText == Help(entry) && !page.Mode.IsVisible && World.All<Correspo.Surface.MailEditorView>(page).All(e => !e.IsVisible), "The page says why too, and offers nothing that can't be done", page.WhyText);
        await World.ShotAsync(window, Path.Combine(suite.Evidence, "replies-readonly-light.png"));
        w.Service.Faults.ReadOnly = false; await window.PageAsync("Reading"); await window.PageAsync(Preferences.Replies); await page.Ready; await World.SettleAsync(100);
        suite.Check(page.WhyText.Length == 0 && page.Mode.IsVisible && page.StatementText == "Automatic replies are off.", "Once the mailbox can be changed again, the page offers the settings", page.WhyText);
        await Cancel(window);
        suite.Check(World.Unhandled.Count == 0, "No unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }
}
