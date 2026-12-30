using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Panes that are told apart by their shade instead of an outline, undo in every field, whole file names and the quiet note about pictures.</summary>
sealed class FieldChecks : IChecks
{
    public string Area => "Panes and fields";
    public int Minimum => 22;
    public int Order => 15;
    static Color Of(Border b) => ((SolidColorBrush)b.Background).Color;
    static AttachmentItem File(string name) => new(name, "application/octet-stream", 90000, AttachmentKind.File, _ => Task.FromResult(new byte[8]));

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "fields", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync();
        await PanesAsync(suite, w, main); await RecipientsAsync(suite, w, main); await FieldsAsync(suite, w, main); await FilesAsync(suite, w, main); await PicturesAsync(suite, w);
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }

    static async Task PanesAsync(Suite suite, World w, MainWindow main)
    {
        Border[] panes = [main.SidePane, main.ListPane, main.ReadPane];
        suite.Check(!w.Desk.Pref.PanelOutlines && panes.All(p => p.BorderThickness == default), "the panes have no outline unless it is switched on");
        foreach (var theme in new[] { "Dark", "Light" })
        {
            await Frames.ThemeAsync(w, theme); main.Shades.Point(null); main.Shades.Use(main.ListPane);
            bool rest = Of(main.ListPane) == Palette.Of("Paper") && Of(main.SidePane) == Palette.Of("Parent") && Of(main.ReadPane) == Palette.Of("Parent");
            main.Shades.Point(main.SidePane); bool under = Of(main.SidePane) == Palette.Of("ColumnHover"); main.Shades.Use(main.SidePane); bool used = Of(main.SidePane) == Palette.Of("Paper") && Of(main.ListPane) == Palette.Of("Parent"); main.Shades.Point(null);
            suite.Check(rest && under && used && new[] { "Paper", "Parent", "ColumnHover", "Bar" }.Select(Palette.Of).Distinct().Count() == 4, theme + ": a pane has one shade at rest, another under the pointer and a third in use, and all differ from the ground around them", $"{rest} {under} {used}");
        }
        main.Shades.Use(main.ListPane); await World.SettleAsync(100);

        // Outlines
        var view = await main.WriteAsync("Outlines"); var send = view.SendButton; var all = World.All<RadioButton>(main.ListPane).FirstOrDefault(b => b.IsVisible && b.IsChecked == true);
        bool Edge(DependencyObject b) => World.All<Border>(b).Any(x => x.IsVisible && x.BorderThickness != default && x.BorderBrush is SolidColorBrush { Color.A: > 0 });
        suite.Check(!Edge(send) && all != null && !Edge(all), "Send and the chosen list filter have no outline");
        Ring.Keys = false; send.Focus(); await World.SettleAsync(50);
        if (!send.IsKeyboardFocused) suite.Untested("a click leaves no ring on a button, and the keyboard's place is a small line on Send", "This window can't take the keyboard now");
        else
        {
            bool quiet = !Ring.GetShown(send) && !Edge(send); view.SubjectBox.Focus(); Ring.Keys = true; send.Focus(); await World.SettleAsync(50);
            suite.Check(quiet && Ring.GetShown(send) && !Edge(send), "a click leaves no ring on a button, and the keyboard's place is a small line on Send", $"{quiet} {Ring.GetShown(send)} {Edge(send)}"); Ring.Keys = false;
        }
        main.Shades.Use(main.ReadPane); await World.SettleAsync(150); var header = World.ById<Border>(view, "Compose.Header");
        suite.Check(Of(header) == Of(main.ReadPane) && view.Editor.Surround == Of(header) && Of(header) == Palette.Of("Paper"), "the header of a draft, its page and their pane have one colour, in use");
        main.Shades.Use(main.ListPane); await World.SettleAsync(150); suite.Check(Of(header) == Of(main.ReadPane) && view.Editor.Surround == Of(header) && Of(header) == Palette.Of("Parent"), "and at rest"); main.Shades.Use(main.ReadPane);
        await w.Desk.DiscardAsync(view.Id);
    }

    static async Task RecipientsAsync(Suite suite, World w, MainWindow main)
    {
        const ModifierKeys ctrl = ModifierKeys.Control;
        await main.SubjectAsync("route 03", Mail.Route); await main.OpenAsync(main.Row(h => h.From.Address == Mail.Marcus, "a message to answer")); var before = main.Compose; World.Click(World.ById<Button>(main.Reader, "Reader.ReplyAll")); var v = await main.ComposerAsync(before); await World.SettleAsync(200);
        string topic = v.SubjectBox.Text; string Now() => $"{string.Join(",", v.To.People.Select(p => p.Address))}/{string.Join(",", v.Cc.People.Select(p => p.Address))}/{string.Join(",", v.Bcc.People.Select(p => p.Address))}";
        string start = Now(); v.To.Add([new("Omar Said", "omar@said.example")]); string added = Now(); v.Cc.Add([new("Nora Falk", "nora@falk.example")]); string both = Now(); v.To.Remove(v.To.People[0]); string removed = Now();
        suite.Check(start.Contains(Mail.Marcus, StringComparison.Ordinal) && new[] { start, added, both, removed }.Distinct().Count() == 4, "in a reply to everyone names are added and taken away", string.Join("  ", start, added, both, removed));
        v.To.Turns(Key.Z, ctrl); string one = Now(); v.Cc.Turns(Key.Z, ctrl); string two = Now(); v.Bcc.Turns(Key.Z, ctrl); string three = Now();
        suite.Check(one == both && two == added && three == start, "Ctrl+Z in To, Cc or Bcc takes the last change of the three back, one at a time", $"{one}  {two}  {three}");
        v.To.Turns(Key.Z, ctrl); suite.Equal(start, Now(), "and stops at the names the message was opened with");
        v.To.Turns(Key.Y, ctrl); v.To.Turns(Key.Z, ctrl | ModifierKeys.Shift); v.To.Turns(Key.Y, ctrl); suite.Equal(removed, Now(), "Ctrl+Y and Ctrl+Shift+Z bring them back");
        v.To.Input.Text = "Pri"; v.To.Turns(Key.Z, ctrl); suite.Equal("", v.To.Input.Text, "letters typed for a name are taken back as well");
        await v.SaveAsync(); suite.Equal(string.Join(",", v.To.People.Select(p => p.Address)), string.Join(",", v.Draft!.To.Select(p => p.Address)), "the saved draft has the names that are shown");
        v.SubjectBox.Focus(); v.SubjectBox.AppendText(" again"); v.SubjectBox.Undo(); suite.Check(v.SubjectBox.Text == topic && !v.SubjectBox.CanUndo, "undo in Subject goes back to the subject the message had, and no further", v.SubjectBox.Text);
        await w.Desk.DiscardAsync(v.Id);
    }

    /// <summary>Writes in every field in sight and takes it back. What was there before must be there again, and nothing further may be undone.</summary>
    static List<string> Wrong(DependencyObject root, out int fields)
    {
        var wrong = new List<string>(); fields = 0;
        foreach (var box in World.All<TextBox>(root).Where(b => b.IsVisible && b.IsEnabled && !b.IsReadOnly && b.IsUndoEnabled && b.TemplatedParent is not ComboBox).ToList())
        {
            fields++; string id = AutomationProperties.GetAutomationId(box) is { Length: > 0 } i ? i : AutomationProperties.GetName(box), before = box.Text;
            // The same event the keyboard brings, also where this window can't have the keyboard.
            if (!box.Focus() || !box.IsKeyboardFocused) box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, null, box) { RoutedEvent = Keyboard.GotKeyboardFocusEvent });
            if (box.CanUndo) { wrong.Add($"{id}: what Correspo filled in can be undone"); continue; }
            box.AppendText("7"); if (!box.CanUndo) { wrong.Add($"{id}: nothing to undo"); continue; }
            box.Undo(); if (box.Text != before || box.CanUndo) wrong.Add($"{id}: '{box.Text}' for '{before}'");
        }
        return wrong;
    }
    static async Task FieldsAsync(Suite suite, World w, MainWindow main)
    {
        async Task See(string where, DependencyObject root, int least) { await World.SettleAsync(250); var wrong = Wrong(root, out int fields); await World.SettleAsync(150); suite.Check(wrong.Count == 0 && fields >= least, $"{where}: undo takes back what was written in each field and nothing else", $"{fields} fields; {string.Join("; ", wrong)}"); }
        await See("the three searches", main, 3);
        Preferences.Open(main); var window = Preferences.Current(w.Desk)!; await See("Preferences", window, 1); window.Close(); await World.SettleAsync(200);
        Tools.People(main); await World.UntilAsync(() => w.Desk.Windows.OfType<PeopleWindow>().Any(), "People"); var people = w.Desk.Windows.OfType<PeopleWindow>().Single(); await See("People", people, 1); people.Close(); await World.SettleAsync(200);
        await Commands.RunAsync(main, MailCommand.NewMeeting, []); await World.UntilAsync(() => w.Desk.Windows.OfType<MeetingWindow>().Any(m => m.IsLoaded), "the meeting"); var meeting = w.Desk.Windows.OfType<MeetingWindow>().Single(); await World.SettleAsync(500);
        await See("a meeting", meeting, 2); var guests = World.All<RecipientBox>(meeting).Where(b => b.IsVisible).ToList();
        guests[0].Add([new("Tom Ellery", Mail.Tom)]); int had = guests[0].People.Count; guests[0].Turns(Key.Z, ModifierKeys.Control); suite.Check(had == 1 && guests[0].People.Count == 0, "a guest added to a meeting can be taken back too", $"{had} {guests[0].People.Count}");
        var answer = Dialog.Answer; Dialog.Answer = (_, options) => Math.Max(0, Array.FindIndex(options, o => o.Contains("Discard", StringComparison.Ordinal) || o.Contains("Don't", StringComparison.Ordinal))); try { meeting.Close(); await World.SettleAsync(300); } finally { Dialog.Answer = answer; }
    }

    static async Task FilesAsync(Suite suite, World w, MainWindow main)
    {
        const string long1 = "Harbour Museum annual report 2026 - final layout with corrections from the board meeting - version 14 approved for print.pdf", long2 = "Translation notes for the bilingual edition, chapters 3 to 9, with open questions for the second reader.docx";
        await main.SubjectAsync("route 03", Mail.Route); var strip = main.Reader.Files;
        List<TextBlock> Names() => [.. World.All<TextBlock>(strip).Where(t => t.IsVisible && t.Text.Contains('.') && t.Text.Length > 7)];
        bool Whole(TextBlock t) { var probe = new TextBlock { Text = t.Text, FontSize = t.FontSize, FontFamily = t.FontFamily, FontWeight = t.FontWeight, TextWrapping = TextWrapping.Wrap }; probe.Measure(new(t.ActualWidth + .5, double.PositiveInfinity)); return probe.DesiredSize.Height <= t.ActualHeight + 1; }
        foreach (double width in new[] { 1440d, 960 })
        {
            main.Width = width; strip.Show([File(long1), File("Budget.xlsx"), File(long2), File("Minutes.docx")]); await World.SettleAsync(300); var names = Names();
            suite.Check(names.Any(t => t.Text == long1) && names.Any(t => t.Text == long2) && names.All(Whole), $"at {width:0} wide long file names are shown whole, on more than one line where they need it", string.Join(" | ", names.Where(t => !Whole(t)).Select(t => t.Text)));
        }
        main.Width = 1440; strip.Show([.. Enumerable.Range(1, 24).Select(i => File($"{i:00} {(i % 3 == 0 ? long1 : i % 3 == 1 ? "Plan.pdf" : long2)}"))]); await World.SettleAsync(300);
        // Until 29 December 2026 they scrolled in a space of their own. The owner: "I should not have to scroll inside a box to see them because I may miss one of them."
        var chips = strip.Chips.Where(b => b.IsVisible).Select(b => b.TransformToAncestor(strip).TransformBounds(new(b.RenderSize))).ToList();
        suite.Check(chips.Count >= 24 && !chips.SelectMany((a, i) => chips.Skip(i + 1).Select(b => Rect.Intersect(a, b))).Any(x => !x.IsEmpty && x.Width > 1 && x.Height > 1) && chips.All(c => c.Bottom <= strip.ActualHeight + 1) && World.All<ScrollViewer>(strip).All(v => v.ScrollableHeight < 1) && main.Reader.Body.ActualHeight >= 60, "twenty-four files with long names are all in sight, don't overlap, and leave the email its last lines", $"{chips.Count} files, the lowest ends at {chips.Select(c => c.Bottom).DefaultIfEmpty().Max():0} of {strip.ActualHeight:0}, density {strip.Density}, email {main.Reader.Body.ActualHeight:0} high");
        string absurd = new string('a', 230) + ".pdf"; suite.Check(AttachmentStrip.Shown(long1) == long1 && AttachmentStrip.Shown(absurd) is var cut && cut.Length < 180 && cut.EndsWith(".pdf", StringComparison.Ordinal), "only a name of more than 180 characters is shortened, in its middle");
        suite.Equal("Cove Energy - AR26 - Design route 03.eml", Files.Titled("RE: Cove Energy | AR26 | Design route 03", ".eml"), "a message saved as a file has its subject for a name, with dashes for the bars");
        await main.OpenAsync(main.Rows[0]);
    }

    static async Task PicturesAsync(Suite suite, World w)
    {
        var made = (FrameworkElement)typeof(ReaderView).GetMethod("Aside", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, ["1 picture could not be loaded.", "Try again", (Action)(() => { })])!;
        var host = new Window { Content = made, Width = 500, Height = 120, ShowActivated = false, ShowInTaskbar = false, Left = -3000, WindowStartupLocation = WindowStartupLocation.Manual }; host.Show(); await World.SettleAsync(100);
        var words = World.All<TextBlock>(made).ToList();
        suite.Check(words.Any(t => t.Text.StartsWith("1 picture", StringComparison.Ordinal) && t.Foreground is SolidColorBrush b && b.Color == Palette.Of("Sub") && t.FontSize <= 13) && World.All<Border>(made).All(b => (b.Background as SolidColorBrush)?.Color.A is null or 0 && (b.BorderThickness == default || b.BorderBrush is not SolidColorBrush { Color.A: > 0 })) && made.DesiredSize.Height <= 34,
            "a picture that could not be loaded is one small quiet line, without a coloured bar", $"{made.DesiredSize.Height:0} high");
        host.Close();
    }
}
