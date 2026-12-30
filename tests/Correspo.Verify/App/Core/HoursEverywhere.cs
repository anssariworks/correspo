using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Correspo.Shell;
using Correspo.Surface;
using MimeKit;
using CalendarMode = Correspo.Shell.CalendarMode;
using static Correspo.Verify.CalendarInvites;
using static Correspo.Verify.CalendarKit;

namespace Correspo.Verify;

/// <summary>
/// A walk through every window and menu that shows a time. In each one everything that can be read, pointed at or heard is looked through for a time on the wrong clock:
/// as it was opened, after the other clock was chosen while it was open, and after that was taken back. Nothing with a time may be cut off, at 100 and at 150 percent.
/// The walk is made twice, begun on either clock, because a window that is opened writes its times in another way than one that is told of the change.
/// </summary>
class HoursEverywhere : IChecks
{
    public virtual string Area => "Hours everywhere";
    protected virtual Hours First => Hours.TwentyFour;
    public virtual int Minimum => 165;
    public int Order => 601;
    public TimeSpan Limit => TimeSpan.FromMinutes(9);

    Suite suite = null!; World w = null!; MainWindow main = null!; int answer;
    readonly List<string> theirs = [], heard = [];
    /// <summary>The line at the bottom is read as it is said, because it is gone before anybody could look.</summary>
    void Hear(Desk desk) => desk.Noticed += n => { if (HourKit.Right(n.Text, Hours.Twelve) || HourKit.Right(n.Text, Hours.TwentyFour)) heard.Add((HourKit.Wrong(n.Text, DayClock.Now) ? "wrong: " : "") + n.Text); };

    // ---- Looking ------------------------------------------------------------------------------------------------------

    static string Tip(object? tip) => tip switch { string s => s, ToolTip t => Tip(t.Content), TextBlock t => t.Text, Panel p => string.Join("\n", p.Children.OfType<object>().Select(Tip)), Decorator d => Tip(d.Child), _ => "" };
    /// <summary>Everything in it that is read, heard by a screen reader or shown under the pointer, also the rows of lists that are closed.</summary>
    static IEnumerable<string> Words(DependencyObject root)
    {
        foreach (var e in World.All<FrameworkElement>(root).Prepend(root as FrameworkElement).OfType<FrameworkElement>().Where(e => e.IsVisible))
        {
            if (e is TextBlock t) yield return t.Text; else if (e is TextBox b) yield return b.Text;
            if (e is ItemsControl many) foreach (var i in many.Items) { yield return i switch { string s => s, ContentControl { Content: string s } => s, ContentControl { Content: TextBlock t2 } => t2.Text, _ => "" }; if (i is FrameworkElement item) yield return AutomationProperties.GetName(item); }
            if (e is MenuItem m) { yield return m.Header as string ?? ""; yield return m.InputGestureText ?? ""; }
            if (e is EventBlock block) yield return block.Spoken;
            foreach (var (text, _) in Drawn(e)) yield return text;
            yield return AutomationProperties.GetName(e); yield return AutomationProperties.GetHelpText(e); yield return AutomationProperties.GetItemStatus(e); yield return Tip(e.ToolTip);
            if (e is Control && UIElementAutomationPeer.CreatePeerForElement(e) is { } peer) { yield return peer.GetName(); if (peer.GetPattern(PatternInterface.Value) is System.Windows.Automation.Provider.IValueProvider v) yield return v.Value ?? ""; }
        }
    }
    /// <summary>The hours over who is free are drawn and not written, so they are read from the drawing.</summary>
    static IEnumerable<(string Text, Rect At)> Drawn(FrameworkElement e)
    {
        static IEnumerable<GlyphRunDrawing> Runs(DrawingGroup? of) => of == null ? [] : of.Children.SelectMany(d => d is GlyphRunDrawing one ? [one] : Runs(d as DrawingGroup));
        return e.GetType().DeclaringType?.DeclaringType == typeof(MeetingAvailability) ? Runs(VisualTreeHelper.GetDrawing(e)).Select(r => (string.Concat(r.GlyphRun.Characters ?? []), r.Bounds)) : [];
    }
    /// <summary>What other people wrote has the times they wrote, and headers of the mail are shown as they came.</summary>
    string Own(string text)
    {
        if (text.Contains("Internet headers", StringComparison.Ordinal)) text = text[..text.IndexOf("Internet headers", StringComparison.Ordinal)];
        // A part of what they wrote, such as a preview that is shortened, is theirs too. A time alone is not: it could as well be one of ours.
        foreach (var said in theirs) { if (text.Length > 12 && said.Contains(text, StringComparison.Ordinal)) return ""; text = text.Replace(said, "", StringComparison.Ordinal); }
        return text;
    }
    void Learn()
    {
        foreach (var h in main.Rows.Select(r => r.Header)) foreach (var said in new[] { h.Subject, h.Preview }.Concat(h.AttachmentNames)) if (said.Length > 4 && (HourKit.Right(said, Hours.Twelve) || HourKit.Right(said, Hours.TwentyFour)) && !theirs.Contains(said)) theirs.Add(said);
    }

    async Task TurnAsync(Hours form)
    {
        // Open preferences show what is chosen in them, not what was saved, so the choice is made there too.
        foreach (var p in Application.Current.Windows.OfType<PreferencesWindow>()) p.Draft.Hours = form;
        w.Desk.Pref.Hours = form; w.Desk.Restyle(); await World.SettleAsync(260);
    }
    /// <param name="live">Whether somebody can choose the other clock while this is open. In front of a question or a form nobody can.</param>
    /// <param name="least">How many texts with a time there have to be, so that looking at an empty window isn't taken for a good one.</param>
    async Task LookAsync(string where, Func<IEnumerable<DependencyObject>> at, FrameWindow? picture = null, string name = "", bool live = true, int least = 1)
    {
        if (DayClock.Now != First) await TurnAsync(First); int step = 0;
        foreach (var form in live ? new[] { First, First.Other(), First } : [First])
        {
            if (DayClock.Now != form) await TurnAsync(form); Learn();
            string how = step++ switch { 0 => "opened", 1 => "with the other clock chosen meanwhile", _ => "and back again" };
            var said = at().SelectMany(Words).Select(Own).Where(t => t.Length > 0).Distinct().ToList(); var wrong = said.Where(t => HourKit.Wrong(t, form)).ToList(); int right = said.Count(t => HourKit.Right(t, form));
            suite.Check(wrong.Count == 0 && right >= least, $"{where}, {how}: every time is on the {form.Called()} clock", wrong.Count > 0 ? string.Join(" | ", wrong.Take(8)) : $"{right} texts with a time, {least} at least");
            if (form == Hours.Twelve && step < 3) Whole(at, $"{where}: nothing with a time is cut off");
            if (picture != null && name.Length > 0 && step < 3) await World.ShotAsync(picture, Path.Combine(suite.Evidence, $"hours-{name}-{(form == Hours.Twelve ? "12" : "24")}{(step == 1 ? "" : "-meanwhile")}.png"));
        }
        if (picture == null || First != Hours.Twelve) return;
        FrameWindow.ForcedTextScale = 1.5; picture.Rescale(); await World.SettleAsync(250);
        try { Whole(at, $"{where}: nor at 150 percent"); if (name.Length > 0) await World.ShotAsync(picture, Path.Combine(suite.Evidence, $"hours-{name}-12-large.png")); }
        finally { FrameWindow.ForcedTextScale = null; picture.Rescale(); await World.SettleAsync(150); }
    }
    void Whole(Func<IEnumerable<DependencyObject>> at, string id)
    {
        var cut = new List<string>();
        foreach (var root in at())
        {
            foreach (var t in World.All<TextBlock>(root).Where(t => t.IsVisible && t.ActualWidth > 0 && Own(t.Text) is var own && HourKit.Right(own, Hours.Twelve)))
            {
                var probe = new TextBlock { Text = t.Text, FontFamily = t.FontFamily, FontSize = t.FontSize, FontWeight = t.FontWeight, FontStyle = t.FontStyle, FontStretch = t.FontStretch, TextWrapping = t.TextWrapping, LineHeight = t.LineHeight }; bool wraps = t.TextWrapping != TextWrapping.NoWrap;
                probe.Measure(new(wraps ? t.ActualWidth + .5 : double.PositiveInfinity, double.PositiveInfinity)); if (wraps ? t.ActualHeight < probe.DesiredSize.Height - 1 : t.ActualWidth < probe.DesiredSize.Width - 1) { cut.Add($"“{t.Text}” {t.ActualWidth:0} of {probe.DesiredSize.Width:0}"); continue; }
                // A place that is narrower than what stands in it cuts it off without moving it.
                for (FrameworkElement? up = t; up != null && up is not ScrollViewer && up != root; up = VisualTreeHelper.GetParent(up) as FrameworkElement)
                    if (LayoutInformation.GetLayoutClip(up) is { } clip && (up == t ? new Rect(t.RenderSize) : t.TransformToAncestor(up).TransformBounds(new(t.RenderSize))) is var part && (clip.Bounds.Right < part.Right - 1.5 && clip.Bounds.Right > part.Left || clip.Bounds.Left > part.Left + 1.5)) { cut.Add($"“{t.Text}” through {clip.Bounds.Width:0} of {part.Width:0}"); break; }
            }
            foreach (var e in World.All<FrameworkElement>(root).Where(e => e.IsVisible)) foreach (var (text, box) in Drawn(e)) if (box.Left < -.5 && box.Right > .5 || box.Right > e.ActualWidth + .5 && box.Left < e.ActualWidth - .5) cut.Add($"the hour “{text}” from {box.Left:0} to {box.Right:0} of {e.ActualWidth:0}");
            foreach (var b in World.All<TimeBox>(root).Where(b => b.IsVisible)) if (b.ExtentWidth > b.ViewportWidth + .6) cut.Add($"the field “{b.Text}” {b.ViewportWidth:0} of {b.ExtentWidth:0}");
        }
        suite.Check(cut.Count == 0, id, string.Join(" | ", cut.Distinct().Take(8)));
    }
    /// <summary>The line at the bottom says for a few seconds what has just been done. That was said on the clock of its moment and goes by itself.</summary>
    void Quiet() => w.Desk.Say("Ready");
    static IEnumerable<DependencyObject> Menus() => World.Menus();
    static async Task CloseMenusAsync() { foreach (var m in World.Menus()) m.IsOpen = false; await World.SettleAsync(80); }

    // ---- The walk -----------------------------------------------------------------------------------------------------

    public async Task RunAsync(Suite s)
    {
        suite = s; theirs.Clear(); heard.Clear(); MeetingForms.Quiet = true; Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answer;
        // A quarter to midnight. What arrives now is of yesterday a moment later.
        var clock = new ShiftedClock(); clock.Advance(DateTime.Today.AddDays(-1).AddHours(23.7) - DateTime.Now); string docs = suite.Folder("documents");
        try
        {
            await using var world = await World.OpenAsync(suite, "walk", prefs: p => { p.Theme = "Light"; p.Hours = First; p.QuietHours = true; }, clock: clock); w = world; main = w.Main; Hear(w.Desk); await w.IndexedAsync();
            await MidnightAsync(clock); await MailAsync(); await WritingAsync(); await CalendarAsync(clock); await PreferencesAsync(docs); await WindowsAsync(); await RareAsync();
        }
        finally { Dialog.Answer = null; KeptSettings.Documents = null; RecentFiles.Folder = null!; FrameWindow.ForcedTextScale = null; DayClock.Use(Hours.TwentyFour); }
        suite.Check(heard.Any(h => h.Contains("Moved to ", StringComparison.Ordinal)) && heard.Any(h => h.Contains("Proposed ", StringComparison.Ordinal)) && heard.Any(h => h.Contains("Goes out ", StringComparison.Ordinal)) && !heard.Any(h => h.StartsWith("wrong: ", StringComparison.Ordinal)), "what the line at the bottom said was on the clock of its moment every time, of an event that moved, a time that was proposed and an email for later", string.Join(" | ", heard.Distinct()));
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    async Task MidnightAsync(ShiftedClock clock)
    {
        const string late = "Late last night"; await w.DeliverAsync(Mail.Dana, Mail.Sam, late, "<p>Good night</p>"); await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == late), "it");
        var at = main.Row(h => h.Subject == late, late).Header.Date.LocalDateTime; string Time(DateTime t) => HourKit.Said(t.TimeOfDay.TotalHours, First); bool Shows(string text) => World.All<TextBlock>(main.List).Any(t => t.IsVisible && t.Text == text);
        suite.Check(await World.SoonAsync(() => Shows(Time(at))), "before midnight a row of today shows the time", Time(at)); clock.Advance(TimeSpan.FromMinutes(40)); main.Turned(); await World.UntilAsync(() => main.Rows[0].Head?.Text == "Yesterday", "midnight");
        string now = $"{at:ddd} {Time(at)}"; suite.Check(await World.SoonAsync(() => Shows(now)) && !World.All<TextBlock>(main.List).Any(t => t.Text.StartsWith("Yesterday ", StringComparison.Ordinal)), "after midnight, under Yesterday, the same row shows the weekday and the time", now);
        clock.Advance(TimeSpan.FromHours(14)); await w.DeliverAsync(Mail.Dana, Mail.Sam, "Early afternoon", "<p>Hello Sam</p>"); await w.DeliverAsync(Mail.Priya, Mail.Sam, "Also this afternoon", "<p>Hello</p>"); main.Turned(); await World.UntilAsync(() => main.Rows.Count(r => r.Head?.Text is "Today" or "Yesterday") == 2, "both parts"); await World.SettleAsync(300);
        suite.Check(Shows(now) && Shows(Time(main.Row(h => h.Subject == "Early afternoon", "it").Header.Date.LocalDateTime)), "today shows the time alone, and the day before its weekday");
    }

    async Task MailAsync()
    {
        await w.ReadAsync("Early afternoon"); await World.SettleAsync(300); await LookAsync("The mailbox with an email", () => [main], main, "main", least: 8);
        var last = main.Compose; World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var v = await main.ComposerAsync(last); World.Click(v.SendButton); await World.UntilAsync(() => w.Received(Mail.Dana, "RE: Early afternoon").Count + w.Received(Mail.Dana, "Re: Early afternoon").Count > 0, "the reply", 20);
        await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Early afternoon" && r.Header.Replied), "the mark", 20); await w.ReadAsync("Early afternoon"); await World.UntilAsync(() => main.Said().Contains("You replied to this message on ", StringComparison.Ordinal), "the bar");
        var open = World.ById<ToggleButton>(main.Reader, "Reader.Expand"); open.IsChecked = true; await World.SettleAsync(200); Quiet(); await LookAsync("An email with all its details and the bar about my answer", () => [main.Reader], main, "answered", least: 3); suite.Check(Texts(main.Reader).Contains("Received", StringComparison.Ordinal), "with the times it was sent and received"); open.IsChecked = false;
        w.Desk.Pref.Compact = true; w.Desk.Restyle(); double wide = main.Width; main.Width = 980; await World.SettleAsync(400); await LookAsync("Compact rows in a small window", () => [main.List], main, "compact", least: 4); w.Desk.Pref.Compact = false; w.Desk.Restyle(); main.Width = wide; await World.SettleAsync(300);
    }

    async Task WritingAsync()
    {
        var v = await main.WriteAsync("Later please"); await v.SaveAsync(); await World.UntilAsync(() => Words(v).Any(t => t.StartsWith("Saved ", StringComparison.Ordinal)), "the note about saving"); Quiet(); await LookAsync("A draft that is being written", () => [v], main, "draft");
        var later = World.ById<Button>(v, "Compose.SendLater"); World.Click(later); await World.UntilAsync(() => World.Menus().Count > 0, "the menu"); await World.SettleAsync(200); await LookAsync("The menu of times to send at", Menus, live: false, least: 3); await World.ShotAsync(main, Path.Combine(suite.Evidence, $"hours-send-menu-{(First == Hours.Twelve ? "12" : "24")}.png")); await CloseMenusAsync();
        await WithAsync<SendTimeDialog>(() => World.Click(v.MoreMenu().OfType<MenuItem>().Single(m => m.Header as string == "Schedule send…")), async d =>
        {
            d.Day.SelectedDate = w.Desk.Work.Now.LocalDateTime.Date.AddDays(1); d.Time.Take("23:30"); await World.SettleAsync(80); await LookAsync("The form for a time to send at", () => [d], d, "send-time", live: false, least: 2); await ListAsync(d.Time, "The list of times under a field");
            d.Time.Text = "half"; d.Time.Take(); await World.SettleAsync(60); await LookAsync("The same form with something that isn't a time", () => [d], live: false); d.Time.Take("9:15 am"); CalendarKit.Press(d, "Schedule");
        });
        await World.UntilAsync(() => Writing.Words(v.Bars).Contains("Goes out tomorrow at", StringComparison.Ordinal), "the bar"); Quiet(); await LookAsync("A draft with a time to go out", () => [v], main, "draft-later", least: 2);
        // It waits here, so that closing asks about it.
        w.Desk.Pref.ScheduleHere = true; var id = v.Id; World.Click(v.SendButton); await World.UntilAsync(() => w.Desk.Work.Outbox.Pending.Any(p => p.Draft == id && p.CanCancel) && main.Compose == null, "the schedule"); await World.SettleAsync(200);
        await LookAsync("What the window says when an email is scheduled", () => [main], live: false, least: 6); Quiet(); await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.UntilAsync(() => main.Rows.Any(r => r.Key.IsLocalDraft && r.Key.DraftId == id), "the Drafts list");
        main.List.SelectedItem = main.Row(h => h.Subject == "Later please", "it"); await World.UntilAsync(() => World.ById<TextBlock>(main, "Waiting.Title").IsVisible, "the pane"); await World.SettleAsync(250); await LookAsync("An email that waits for its time, in its list, on its page and at the bottom", () => [main], main, "waiting", least: 3);
        suite.Check(World.ById<TextBlock>(main, "Waiting.Title").Text == "Goes out tomorrow at " + HourKit.Said(9.25, First) && main.Row(h => h.Subject == "Later please", "it").Stage == "Sends tomorrow " + HourKit.Said(9.25, First), "all three name its time", World.ById<TextBlock>(main, "Waiting.Title").Text);
        Dialog.Asked.Clear(); answer = 1; main.Close(); await World.UntilAsync(() => Dialog.Asked.Count > 0, "the question"); await World.SettleAsync(300); suite.Check(main.IsVisible && string.Join(" ", Dialog.Asked) is var asked && asked.Contains(HourKit.Said(9.25, First), StringComparison.Ordinal) && !HourKit.Wrong(asked, First), "the question before closing names it too", string.Join(" ", Dialog.Asked)); answer = 0;
        await w.Desk.DiscardAsync(id); await World.UntilAsync(() => w.Desk.Work.Outbox.Pending.Count == 0, "the end"); w.Desk.Pref.ScheduleHere = false; await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(200);
    }
    /// <summary>The list hangs in a window of its own.</summary>
    async Task ListAsync(TimeBox box, string where)
    {
        IEnumerable<DependencyObject> Open() => PresentationSource.CurrentSources.OfType<PresentationSource>().Where(s => s.CheckAccess() && s.RootVisual is not (null or Window)).Select(s => (DependencyObject)s.RootVisual).Where(r => World.All<ListBoxItem>(r).Any(i => i.IsVisible));
        box.IsDropDownOpen = true; await World.SettleAsync(200); await LookAsync(where, Open, live: false, least: 48); box.IsDropDownOpen = false; await World.SettleAsync(60);
    }

    async Task CalendarAsync(ShiftedClock clock)
    {
        var view = await CalendarKit.CalendarAsync(w); var book = view.Book; await using var nadia = await Colleague.SitAsync(suite, w, Nadia); Hear(nadia.Desk); var day = NextMonday(book.Today).AddDays(7); Quiet();
        // Hers, at the time of the meeting to come, so that there is something to say about it.
        var m = await EditorAsync(nadia.Desk, () => CalendarBook.For(nadia.Desk).New(nadia.Stage, day.AddHours(16), day.AddHours(21))); m.TitleBox.Text = "Binding"; World.Click(m.SendButton); await ClosedAsync(nadia.Desk, m);
        m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(14.5), day.AddHours(15.25))); m.Zone = CalendarTime.Zone("Europe/London")!; m.StartTime.Take("14:30"); m.EndTime.Take("15:15"); m.TitleBox.Text = "Paper samples"; m.Required.Add([new("Nadia Khoury", Nadia), new("Priya Raman", Priya)]); await World.SettleAsync(700); await m.Availability.Loading; await World.SettleAsync(150);
        await LookAsync("A meeting that is being planned, in another time zone, with who is free", () => [m], m, "meeting", least: 6); await ListAsync(m.StartTime, "The list of times in a meeting");
        // What the field says about something that isn't a time names an example, also when the clock is changed while it stands there.
        m.StartTime.Text = "half"; m.StartTime.Take(); await LookAsync("The same meeting with something that isn't a time", () => [m.StartTime]); m.StartTime.Take("14:30"); m.EndTime.Take("15:15"); World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view);
        // An event of nobody else, on the days that every view shows, and one that is only kept here.
        m = await EditorAsync(w.Desk, () => book.New(w.Main, day.AddHours(9.25), day.AddHours(10))); m.TitleBox.Text = "Route plan"; World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view);
        await GoAsync(view, day); m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, Block(view, "Paper samples").Item.Event)); m.PlaceBox.Text = "Studio 4"; await World.SettleAsync(60); m.Press(Key.S, ModifierKeys.Control); await World.SettleAsync(600); m.Close(); await World.SettleAsync(200); await LoadedAsync(view);
        foreach (var mode in new[] { CalendarMode.Day, CalendarMode.WorkWeek, CalendarMode.Week, CalendarMode.Month, CalendarMode.Agenda })
        {
            view.SetMode(mode); await GoAsync(view, day); await LookAsync($"The calendar by {mode switch { CalendarMode.Day => "the day", CalendarMode.WorkWeek => "the working week", CalendarMode.Week => "the week", CalendarMode.Month => "the month", _ => "the list" }}", () => [view], main, "calendar-" + mode.ToString().ToLowerInvariant(), least: 3);
            if (mode is CalendarMode.Day or CalendarMode.Week) { string three = First == Hours.Twelve ? "3 PM" : "15:00"; suite.Check(World.All<TextBlock>(view).Any(t => t.Text == three), $"the hours beside {mode} are on the clock that was chosen", three); }
        }
        suite.Check(Texts(view.DraftRows).Contains("not sent", StringComparison.Ordinal) && HourKit.Right(Texts(view.DraftRows), First), "what was not sent is listed with its time", Texts(view.DraftRows));
        view.SetMode(CalendarMode.Day); await GoAsync(view, book.Today); await LookAsync("Today, with the line at this moment", () => [view], live: true, least: 1); view.SetMode(CalendarMode.WorkWeek); await GoAsync(view, day);
        // While something is dragged, its time goes along.
        var plan = Block(view, "Route plan"); var from = view.Hours.PointOf(plan.Item.Start.AddMinutes(20), .3); var to = new Point(from.X, from.Y + view.Hours.RowHeight * 9); view.Hours.Press(from, plan); view.Hours.DragTo(new(from.X, from.Y + 30)); view.Hours.DragTo(to); await World.SettleAsync(80);
        suite.Check(Words(view).Any(t => t.Contains("Route plan", StringComparison.Ordinal) && t.Contains(HourKit.Said(13.75, First) + "–", StringComparison.Ordinal)), "an event that is dragged says where it would go", string.Join(" | ", Words(view).Where(t => t.Contains("Route plan", StringComparison.Ordinal)).Distinct())); await LookAsync("The calendar while an event is dragged", () => [view], live: false); view.Hours.Release(); await World.SettleAsync(80); await view.Working; await LoadedAsync(view);

        // The invitation, as the other person has it.
        var invitation = await RowAsync(nadia.Desk, Nadia, "invitation", h => h.Subject == "Paper samples"); var bar = await nadia.Stage.ShowAsync(invitation); suite.Check(bar.Conflict.Contains("Binding", StringComparison.Ordinal), "her own event is in the way", bar.Conflict); await LookAsync("The bar over an invitation, with what is in the way", () => World.All<MeetingBar>(nadia.Stage), nadia.Stage, "invitation", least: 2);
        await WithAsync<ProposeDialog>(() => World.Click(CalendarKit.Button(bar, "Propose new time")), async d => { d.Day.SelectedDate = day; d.From.Take("17:30"); await World.SettleAsync(500); await LookAsync("The form for another time", () => [d], d, "propose", live: false, least: 3); CalendarKit.Press(d, "Send proposal"); }); await World.SettleAsync(300);
        var hers = (await nadia.Calendar.EventByUidAsync(Nadia, Block(view, "Paper samples").Item.Event.Uid, null, default))!; m = await EditorAsync(nadia.Desk, () => MeetingWindow.Open(nadia.Stage, hers, SeriesScope.WholeSeries)); await LookAsync("A meeting I am invited to", () => [m], m, "invited", least: 2);
        await WithAsync<ForwardDialog>(() => World.Click(World.ById<Button>(m, "Event.Forward")), async d => { await LookAsync("The form to forward a meeting", () => [d], d, "forward", live: false); CalendarKit.Press(d, "Cancel"); }); m.Close(); await ClosedAsync(nadia.Desk, m);
        var stage = new ReadingStage(w.Desk); var counter = await stage.ShowAsync(await RowAsync(w.Desk, Sam, "proposal", h => h.Subject == "New Time Proposed: Paper samples")); await LookAsync("The bar over a proposal", () => World.All<MeetingBar>(stage), stage, "proposal", least: 2);
        await LoadedAsync(view); m = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, Block(view, "Paper samples").Item.Event)); suite.Check(Texts(m.Responses).Contains("Proposes ", StringComparison.Ordinal) && HourKit.Right(Texts(m.Responses), First), "the organiser sees when somebody answered and what they propose", Texts(m.Responses)); await LookAsync("A meeting of my own with answers and changes that were not sent", () => [m], m, "organiser", least: 4); m.Close(); await World.SettleAsync(300);
        if (w.Desk.Windows.Contains(m)) { m.Abandon(); await ClosedAsync(w.Desk, m); }
        Dialog.Asked.Clear(); answer = 0; World.Click(CalendarKit.Button(counter, "Accept proposal")); await counter.Working; await World.SettleAsync(500); stage.Close(); await LoadedAsync(view);
        suite.Check(HourKit.Right(string.Join(" ", Dialog.Asked), First) && !HourKit.Wrong(string.Join(" ", Dialog.Asked), First), "and the question before the meeting moves has the clock that was chosen", string.Join(" ", Dialog.Asked));
        // The first invitation is about a time that has passed over to another.
        for (int i = 0; i < 40 && !(bar = await nadia.Stage.ShowAsync(invitation)).Headline.Contains("out of date", StringComparison.Ordinal); i++) await World.SettleAsync(250);
        suite.Check(bar.Headline == "This invitation is out of date" && Texts(bar).Contains("The meeting is on ", StringComparison.Ordinal), "the first invitation says when the meeting is now", Texts(bar)); await LookAsync("The bar over an invitation that is out of date", () => World.All<MeetingBar>(nadia.Stage), nadia.Stage, "out-of-date", least: 2);
        // Two people changed the same thing.
        var call = Block(view, "Route plan").Item.Event; CalendarEvent Later(int minutes) => call with { Start = call.Start.AddMinutes(minutes), End = call.End.AddMinutes(minutes) }; var asks = Dialog.Answer; Dialog.Answer = null;
        await WithAsync<Dialog>(() => ClashDialog.Ask(w.Main, book, new EventClash(EventPart.Time, call, Later(90), Later(60)), "Keep editing"), async d => { await LookAsync("The question about an event that was changed twice", () => [d], d, "clash", live: false); CalendarKit.Press(d, "Keep editing"); }); Dialog.Answer = asks;

        // A reminder.
        var soon = w.Desk.Work.Now.LocalDateTime.AddMinutes(9); soon = soon.Date.AddMinutes(Math.Floor(soon.TimeOfDay.TotalMinutes)); m = await EditorAsync(w.Desk, () => book.New(w.Main, soon, soon.AddMinutes(30))); m.TitleBox.Text = "Call the printer"; World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view); book.State.Remind = true;
        for (int i = 0; i < 40 && book.Reminders.Window == null; i++) { await book.Reminders.CheckAsync(); await World.SettleAsync(100); }
        suite.Check(book.Reminders.Window != null, "the reminder comes"); if (book.Reminders.Window is { } remind) { await LookAsync("The reminders", () => [remind], remind, "reminders"); World.Click(remind.DismissAll); await World.SettleAsync(300); }
        main.Press(Key.D1, ModifierKeys.Control, MainWindow.PressFrom.List); await World.SettleAsync(300);
    }

    async Task PreferencesAsync(string docs)
    {
        string Other(string what) => "Appearance." + what; bool Main(Hours form) => Words(main.List).Select(Own).Where(t => t.Length > 0).ToList() is var said && said.Any(t => HourKit.Right(t, form)) && !said.Any(t => HourKit.Wrong(t, form));
        // The choice itself, pressed as a person presses it.
        await TurnAsync(First); Quiet(); var p = await w.OpenPreferencesAsync("Appearance"); suite.Check(World.ById<RadioButton>(p, Other(First.Called())).IsChecked == true && World.ById<RadioButton>(p, Other(First.Other().Called())).IsChecked == false, "the page Appearance shows the clock that is chosen"); var choice = World.ById<RadioButton>(p, Other(First.Called())); World.All<PreferenceForm>(p).First(f => f.IsVisible && f.IsAncestorOf(choice)).Reveal(choice); await World.SettleAsync(200); await World.ShotAsync(p, Path.Combine(suite.Evidence, $"hours-choice-{(First == Hours.Twelve ? "12" : "24")}.png"));
        World.Click(World.ById<RadioButton>(p, Other(First.Other().Called()))); await World.SettleAsync(250); suite.Check(DayClock.Now == First.Other() && Main(First.Other()) && Words(p).Any(t => HourKit.Right(t, First.Other())) && !Words(p).Any(t => HourKit.Wrong(t, First.Other())) && w.Desk.Pref.Hours == First, "a press on the other one shows it at once, on the page and in the window behind it, before anything is saved", $"{DayClock.Now}, saved {w.Desk.Pref.Hours}: " + string.Join(" | ", Words(p).Concat(Words(main.List)).Select(Own).Where(t => HourKit.Wrong(t, First.Other())).Take(6)));
        await World.ShotAsync(main, Path.Combine(suite.Evidence, $"hours-behind-{(First == Hours.Twelve ? "24" : "12")}.png")); World.Click(World.ById<Button>(p, "Preferences.Cancel")); await World.UntilAsync(() => !p.IsVisible, "the window to close"); await World.SettleAsync(250); suite.Check(DayClock.Now == First && Main(First) && w.Desk.Pref.Hours == First, "Cancel puts it back everywhere");
        p = await w.OpenPreferencesAsync("Appearance"); World.Click(World.ById<RadioButton>(p, Other(First.Other().Called()))); await World.SettleAsync(100); World.Click(p.SaveButton); await World.UntilAsync(() => !p.IsVisible, "saving"); await World.SettleAsync(250);
        suite.Check(DayClock.Now == First.Other() && Main(First.Other()) && Settings.Load(Path.Combine(w.Profile, "settings.json")).Hours == First.Other(), "Save changes keeps it, in the window and in the settings", $"{DayClock.Now}, {Settings.Load(Path.Combine(w.Profile, "settings.json")).Hours}: " + string.Join(" | ", Words(main.List).Select(Own).Where(t => HourKit.Wrong(t, First.Other())).Take(6))); await TurnAsync(First); w.Desk.SavePreferences();
        // The start and the end of the page, by the words somebody would look for.
        p = await w.OpenPreferencesAsync("Appearance"); await LookAsync("Preferences, Appearance", () => [p], p, "pref-appearance", least: 2); World.Click(World.ById<Button>(p, "Preferences.Cancel")); await World.UntilAsync(() => !p.IsVisible, "the window to close");

        w.Desk.Pref.Notifications = true; w.Desk.Pref.PausedUntil = w.Desk.Clock.GetLocalNow().AddHours(1); p = await w.OpenPreferencesAsync("Notifications"); await World.SettleAsync(150); suite.Check(World.All<TextBlock>(p).Any(t => t.IsVisible && t.Text.StartsWith("Until ", StringComparison.Ordinal)), "the page says until when notices rest");
        await LookAsync("Preferences, Notifications, with quiet hours and a pause", () => [p], p, "pref-notices", least: 48); World.Click(World.ById<Button>(p, "Preferences.Cancel")); await World.UntilAsync(() => !p.IsVisible, "the window to close"); w.Desk.Pref.Notifications = false; w.Desk.Pref.PausedUntil = null;

        KeptSettings.Documents = docs; string file = w.Desk.Kept.Place!; Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, "{}"); File.SetLastWriteTime(file, DateTime.Today.AddHours(-9.5));
        p = await w.OpenPreferencesAsync(Preferences.Accounts); suite.Check(World.ById<TextBlock>(p, "Accounts.KeptPlace").Text.Contains(HourKit.Said(14.5, First), StringComparison.Ordinal), "the page Accounts says when the file with the settings was written", World.ById<TextBlock>(p, "Accounts.KeptPlace").Text); World.ById<TextBlock>(p, "Accounts.KeptPlace").BringIntoView(); await LookAsync("Preferences, Accounts", () => [p], p, "pref-accounts"); World.Click(World.ById<Button>(p, "Preferences.Cancel")); await World.UntilAsync(() => !p.IsVisible, "the window to close"); KeptSettings.Documents = null;

        // Automatic replies: their page, what it says once they are on, and the bottom of the window.
        p = await ToolBench.OpenAsync<PreferencesWindow>(() => Tools.AutomaticReplies(main)); await World.UntilAsync(() => p.Replies != null, "the page"); var page = p.Replies!; await page.Ready; ToolBench.Pick(page.Mode, (int)AutoReplyMode.Scheduled); await World.UntilAsync(() => page.EditorReady(page.Side.Selected), "the text", 25); await World.SettleAsync(150);
        await ToolBench.TypeAsync(page.EditorOf(page.Side.Selected)!, "Away"); page.Start.Day.SelectedDate = page.End.Day.SelectedDate = w.Desk.Work.Now.LocalDateTime.Date; page.Start.Time.Take("00:30"); page.End.Time.Take("22:45"); await World.SettleAsync(100); await LookAsync("Preferences, Automatic replies", () => [p], p, "pref-replies", least: 2); await ListAsync(page.Start.Time, "The list of times for automatic replies");
        World.Click(p.SaveButton); await ToolBench.ClosedAsync(p); await World.UntilAsync(() => Words(main).Any(t => t.StartsWith("Automatic replies are on for ", StringComparison.Ordinal)), "the sign at the bottom"); Quiet(); await World.SettleAsync(100);
        suite.Check(Words(main).First(t => t.StartsWith("Automatic replies are on for ", StringComparison.Ordinal)).Contains(HourKit.Said(22.75, First), StringComparison.Ordinal), "the bottom of the window says until when they go out"); await LookAsync("The window while automatic replies go out", () => [main], least: 4);
        p = await ToolBench.OpenAsync<PreferencesWindow>(() => Tools.AutomaticReplies(main)); await World.UntilAsync(() => p.Replies != null, "the page"); await p.Replies!.Ready; await World.SettleAsync(200); await LookAsync("Automatic replies that are on", () => [p], least: 2); ToolBench.Pick(p.Replies.Mode, (int)AutoReplyMode.Off); await World.SettleAsync(80); World.Click(p.SaveButton); await ToolBench.ClosedAsync(p); Quiet();
    }

    async Task WindowsAsync()
    {
        await main.NavigateAsync(new Place(ListScope.Latest)); var item = await w.FindAsync("Early afternoon"); var own = MessageWindow.Open(w.Desk, item.Row); await World.UntilAsync(() => own.Reader.Row?.Key == item.Key, "the email"); await World.SettleAsync(300); await LookAsync("An email in its own window", () => [own], own, "window", least: 2); own.Close();
        string file = Path.Combine(w.Profile, "from a file.eml"); var letter = Reading.Letter(Mail.Dana, "From a file"); letter.Date = new(DateTime.Today.AddDays(-2).AddHours(16.75)); letter.WriteTo(file); await new AttachedMessage(w.Desk, main).OpenAsync(file); var preview = await Reading.PreviewAsync();
        suite.Check(Words(preview).Any(t => t.StartsWith("Date: ", StringComparison.Ordinal) && t.EndsWith(HourKit.Said(16.75, First), StringComparison.Ordinal)), "an email from a file has its date as every other", string.Join(" | ", Words(preview).Where(t => t.StartsWith("Date", StringComparison.Ordinal)).Distinct())); await LookAsync("An email from a file", () => [preview], preview, "file"); preview.Close(); await World.SettleAsync(150);
        string saved = await PrintWindow.TextAsync(w.Desk, item.Row); saved = saved.Split('\n').First(l => l.StartsWith("Sent:", StringComparison.Ordinal)); suite.Check(HourKit.Right(saved, First) && !HourKit.Wrong(saved, First), "an email that is saved as text has its time so as well", saved);
        MessageSource.Show(w.Desk, main, item.Row); PreviewWindow? details = null; await World.UntilAsync(() => (details = Application.Current.Windows.OfType<PreviewWindow>().FirstOrDefault(d => d.IsLoaded)) != null, "the details"); await World.SettleAsync(150); await LookAsync("The details of an email", () => [details!], details, "details"); details!.Close(); await World.SettleAsync(100);

        await Commands.RunAsync(main, MailCommand.Print, [item.Row]); await World.UntilAsync(() => Application.Current.Windows.OfType<PrintWindow>().Any(x => x.View.Shown != null), "the print preview", 20); var print = Application.Current.Windows.OfType<PrintWindow>().Single(); await World.SettleAsync(300); int again = 0;
        foreach (var form in new[] { First, First.Other(), First })
        {
            if (DayClock.Now != form) { await TurnAsync(form); await World.SettleAsync(900); } string head = await print.View.PageAsync("document.querySelector('table').innerText"); suite.Check(HourKit.Right(head, form) && !HourKit.Wrong(head, form), $"The page to print, {(form != First ? "with the other clock chosen meanwhile" : again++ == 0 ? "opened" : "and back again")}: its time is on the {form.Called()} clock", head);
            if (form == First) await World.ShotAsync(print, Path.Combine(suite.Evidence, $"hours-print-{(form == Hours.Twelve ? "12" : "24")}.png"));
        }
        print.Close(); await World.SettleAsync(150);
        // An answer quotes the email with the time as other mail programs write it, whatever clock is chosen here.
        var last = main.Compose; await w.ReadAsync("Early afternoon"); World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var v = await main.ComposerAsync(last); await World.SettleAsync(300); string quoted = await v.Editor.HtmlAsync(); var sent = item.Header.Sent.LocalDateTime;
        suite.Check(quoted.Replace('\u202F', ' ').Contains(sent.ToString("f", new CultureInfo("en-US")).Replace('\u202F', ' '), StringComparison.Ordinal), "the Sent line in an answer keeps the form of Windows", quoted.Length > 900 ? quoted[..900] : quoted);
        await FilesAsync(v); await main.CloseDraftAsync(main.Drafts[0]);
    }

    async Task FilesAsync(ComposeView v)
    {
        string links = Path.Combine(w.Profile, "Recent"), made = Path.Combine(w.Profile, "Route plan.docx"), old = Path.Combine(w.Profile, "Prices.xlsx"); Directory.CreateDirectory(links); foreach (var f in new[] { made, old }) { File.WriteAllText(f, "x"); File.SetLastWriteTime(f, DateTime.Now.AddDays(-9)); }
        ReadyFileChecks.Shortcut(links, made, 0); ReadyFileChecks.Shortcut(links, old, 24 * 60); RecentFiles.Folder = links; var button = World.ById<Button>(v, "Compose.Attach"); await v.Enclosed.OfferFilesAsync(button); await World.UntilAsync(() => World.Menus().Count > 0, "the files"); await World.SettleAsync(150);
        var times = World.Menus().SelectMany(m => m.Items.OfType<MenuItem>()).Select(i => i.InputGestureText).Where(t => t.Length > 0).ToList(); suite.Check(times.Count >= 2 && times.Contains($"{DateTime.Now.AddDays(-1):ddd}"), "a file from yesterday has its weekday", string.Join(", ", times)); await LookAsync("The files opened last", Menus, live: false); await CloseMenusAsync();
        await WithAsync<Dialog>(() => World.Click(v.MoreMenu().OfType<MenuItem>().Single(m => m.Header as string == "Attach an email…")), async d => { await World.UntilAsync(() => World.All<ListBoxItem>(d).Count() > 3, "the emails"); await World.SettleAsync(200); await LookAsync("The list of emails to attach", () => [d], d, "attach-email", live: false, least: 3); CalendarKit.Press(d, "Cancel"); });
    }

    async Task RareAsync()
    {
        var asks = Dialog.Answer; var row = (await w.FindAsync("Also this afternoon")).Row; var d = await SignatureAndFolderChecks.DialogAsync(() => World.Click(SignatureAndFolderChecks.Item(Commands.FlagMenu(main, [row]), "Choose a date…"))); World.All<CheckBox>(d).Single().IsChecked = true; var time = World.All<TimeBox>(d).Single(); time.IsEnabled = true; time.Take("22:30"); await World.SettleAsync(80);
        await LookAsync("The form for a follow-up", () => [d], d, "follow-up", live: false); time.Text = "soon"; World.Click(World.ById<Button>(d, "Dialog.Save")); await World.SettleAsync(80); suite.Check(d.IsVisible && Texts(d).Contains("Enter a time such as " + DayClock.Example, StringComparison.Ordinal), "and it names a time in the form that is chosen", Texts(d)); World.Click(World.ById<Button>(d, "Dialog.Cancel")); await World.SettleAsync(150);

        // Taking a message back.
        const string wrong = "Harbour Logistics | Draft figures"; var key = await w.SendAsync(ToolBench.Sam, ToolBench.Tom, wrong, "These are the draft figures."); var sent = await w.RowAsync(key); var own = MessageWindow.Open(w.Desk, sent); await World.UntilAsync(() => own.Reader.Row?.Key == key, "the sent message"); await World.SettleAsync(300);
        var ask = await ToolBench.OpenAsync<RecallDialog>(() => _ = Commands.RunAsync(main, MailCommand.Recall, [sent])); await LookAsync("The question before a recall", () => [ask], ask, "recall", live: false); ask.Press("Dialog.Recall message"); await ToolBench.ClosedAsync(ask); await World.UntilAsync(() => World.All<RecallBar>(own).Any(b => b.IsVisible), "the bar"); await World.SettleAsync(200);
        await LookAsync("A message that was called back", () => [own], own, "recalled", least: 2); var list = await ToolBench.OpenAsync<RecallDetails>(() => own.Press("Bar.Details")); await LookAsync("How a recall went", () => [list], list, "recall-details", live: false); list.Press("Dialog.Close"); await ToolBench.ClosedAsync(list); own.Close();

        // The email about an update, and the introduction, which look like mail and are drawn here.
        await main.NavigateAsync(new Place(ListScope.Latest)); main.ShowNews(News.Latest()); await World.SettleAsync(250); Quiet(); await LookAsync("The email about an update", () => [main.NewsShown!], main, "news");
        var (fresh, start) = await WelcomeChecks.FirstAsync(suite.Folder("first"), "Light"); fresh.Desk.Pref.Hours = First; fresh.Desk.Restyle(); fresh.Welcome!.Subjects.SelectedIndex = 0; await World.SettleAsync(150); fresh.Welcome.Messages.SelectedIndex = 1; await World.SettleAsync(300); await LookAsync("The introduction", () => [fresh.Welcome!], fresh, "welcome", live: false, least: 3); fresh.Close(); await World.SoonAsync(() => start.IsCompleted);
        Dialog.Answer = asks;
    }
}

/// <summary>The same walk, begun with "2:30 PM" in place of "14:30".</summary>
sealed class HoursEverywhereHalf : HoursEverywhere
{
    public override string Area => "Hours everywhere, 12-hour";
    protected override Hours First => Hours.Twelve;
    public override int Minimum => 215;
}
