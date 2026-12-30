using System.Globalization;

namespace Correspo.Shell;

/// <summary>The same thing was changed here and somewhere else. Says what it is now and what was entered here, and asks which of the two it shall be.</summary>
static class ClashDialog
{
    const string Title = "Changed somewhere else";
    static string Text(string name, IEnumerable<string> lines) => $"{name} changed somewhere else in the meantime.\n{string.Join("\n", lines)}\nNothing has been saved or sent yet.";
    static string Both(string name, string? there, string? here) => there == null || here == null ? $"{name}: different there too." : $"{name}: now {there}. Yours: {here}.";
    /// <summary>Stores what is different from what was opened. Where the same was changed elsewhere it asks, and false says that the person went back to look at it.</summary>
    public static async Task<bool> StoreAsync<T>(FrameWindow owner, string name, T left, T? opened, Func<T, T?, Task> store) where T : class
    {
        for (;;)
            try { await store(left, opened); return true; }
            catch (ChangeClash<T> clash)
            {
                if (Dialog.Ask(owner, Title, Text(name, clash.Both.Select(b => Both(b.Name, b.Now, b.Mine))), "Use mine", "Keep editing") != 0) return false;
                (left, opened) = (clash.Mine, clash.Now);
            }
    }

    public enum Choice { Mine, Theirs, Back }
    public static Choice Ask(FrameWindow owner, CalendarBook book, EventClash clash, string back) =>
        Dialog.Ask(owner, Title, Text($"“{CalendarBook.TitleOf(clash.Now)}” was", Named(book, clash)), "Use mine", "Keep the other", back) switch { 0 => Choice.Mine, 1 => Choice.Theirs, _ => Choice.Back };
    static IEnumerable<string> Named(CalendarBook book, EventClash clash)
    {
        var (now, left) = (clash.Now, clash.Left); bool Is(EventPart p) => (clash.Parts & p) != 0;
        static string Or(string text) => text.Trim() is { Length: > 0 } t ? $"“{t}”" : "empty"; static string Yes(bool on) => on ? "on" : "off"; static string Before(CalendarEvent e) => e.ReminderMinutes is { } m ? m == 0 ? "at the start" : CalendarTime.Length(TimeSpan.FromMinutes(m)) + " before" : "none";
        string When(CalendarEvent e) => book.When(book.Place(e));
        string Often(CalendarEvent e) => CalendarTime.Zone(e.TimeZone) is { } zone ? Repeat.Read(e.RecurrenceRule, CalendarTime.In(e.Start, zone).DateTime, zone).Describe() + ", " + CalendarTime.City(zone) : e.TimeZone;
        if (Is(EventPart.Title)) yield return Both("Title", Or(now.Title), Or(left.Title));
        if (Is(EventPart.Time)) yield return When(now) != When(left) ? Both("Time", When(now), When(left)) : Both("Repeat", Often(now), Often(left));
        if (Is(EventPart.Location)) yield return Both("Location", Or(now.Location), Or(left.Location));
        if (Is(EventPart.Description)) yield return Both("Description", null, null);
        if (Is(EventPart.Online)) yield return Both("Online meeting", null, null);
        if (Is(EventPart.Responses)) yield return Both("Request responses", Yes(now.RequestResponses), Yes(left.RequestResponses));
        if (Is(EventPart.Proposals)) yield return Both("Allow new time proposals", Yes(now.AllowProposals), Yes(left.AllowProposals));
        if (Is(EventPart.HiddenPeople)) yield return Both("Hide attendee list", Yes(now.HideAttendees), Yes(left.HideAttendees));
        if (Is(EventPart.Reminder)) yield return Both("Reminder", Before(now), Before(left));
        if (Is(EventPart.ShowAs)) yield return Both("Show as", EventBlock.ShowAs(now.ShowAs), EventBlock.ShowAs(left.ShowAs));
        if (Is(EventPart.Private)) yield return Both("Private", Yes(now.Private), Yes(left.Private));
    }
}

/// <summary>A date that is always there. The plain box empties itself when its text is deleted, and when the chosen day in its month is pressed once more with Ctrl. Here the date of before comes back.</summary>
public sealed class DateBox : DatePicker
{
    DateTime last;
    static DateBox()
    {
        var basis = SelectedDateProperty.GetMetadata(typeof(DatePicker)).CoerceValueCallback;
        SelectedDateProperty.OverrideMetadata(typeof(DateBox), new FrameworkPropertyMetadata { CoerceValueCallback = (d, value) => { var box = (DateBox)d; box.last = value as DateTime? ?? box.last; return basis(d, box.last); } });
    }
    public DateBox(DateTime value)
    {
        last = value; SelectedDate = value; Width = 156; Height = Metric.Field; SetResourceReference(StyleProperty, typeof(DatePicker));
        PreviewKeyDown += (_, e) => { if (e.Key is Key.F4 or Key.Down && !IsDropDownOpen) { IsDropDownOpen = true; e.Handled = true; } };
    }
    protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusWithinChanged(e);
        if (!IsKeyboardFocusWithin && string.IsNullOrWhiteSpace(Text)) Text = last.ToString("d", CultureInfo.CurrentCulture);
    }
}

static class MeetingForms
{
#if CHECKS
    /// <summary>Set by checks, so forms they open don't take the keyboard from whoever is using this PC.</summary>
    internal static bool Quiet;
#endif
    public static T Hush<T>(T window) where T : Window
    {
#if CHECKS
        if (Quiet) window.ShowActivated = false;
#endif
        return window;
    }
    public static void Front(Window window)
    {
#if CHECKS
        if (Quiet) return;
#endif
        if (!window.IsActive) window.Activate();
    }
    public static DateBox Date(string name, DateTime value, WeekShape week) => new DateBox(value).Weeks(week).Named(name);
    /// <summary>The month that opens from a date begins its weeks where the calendar does.</summary>
    public static T Weeks<T>(this T box, WeekShape week) where T : DatePicker { box.FirstDayOfWeek = week.First; return box; }
    public static TextBox Lines(string name, string text = "") => new TextBox { Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 84, MaxHeight = 200, Padding = Tools.FieldPad, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top }.Named(name);
    /// <summary>Arabic typed in a plain box runs right to left, as in the message editor.</summary>
    public static T Directed<T>(T box) where T : TextBox { void Turn() => box.FlowDirection = Direction.IsRightToLeft(box.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; box.TextChanged += (_, _) => Turn(); Turn(); return box; }
}

/// <summary>A question with room for a few words. Null means the user backed out.</summary>
sealed class CommentDialog : ToolDialog
{
    internal TextBox Comment { get; }
    CommentDialog(FrameWindow owner, string title, string text, string label, string yes, string no, bool red) : base(owner, title, 480)
    {
        Put(Wrapped(text, "Ink", Type.Body)); var name = Put(Tools.FieldLabel(label), Space.X4); name.HorizontalAlignment = HorizontalAlignment.Left;
        Comment = Put(MeetingForms.Directed(MeetingForms.Lines(label).Id("Dialog.Comment")), Space.X1 + 2);
        var go = Add(yes, 0, primary: true); go.IsDefault = false; if (red) go.Red(); Add(no, -1); Loaded += (_, _) => Comment.Focus();
    }
    /// <param name="red">What it confirms can't be taken back.</param>
    public static string? Ask(FrameWindow owner, string title, string text, string label, string yes, string no, bool red = false)
    {
        var d = MeetingForms.Hush(new CommentDialog(owner, title, text, label, yes, no, red));
        return d.ShowDialog() == true ? d.Comment.Text.Trim() : null;
    }
}

/// <summary>Another time for somebody else's meeting, with what the user's own calendar and the colleagues' say about it.</summary>
sealed class ProposeDialog : ToolDialog
{
    public sealed record Proposal(DateTime Start, DateTime End, ResponseStatus Response, string? Comment);
    internal DatePicker Day { get; } internal TimeBox From { get; } = new TimeBox("Start time").Id("Propose.Start"); internal TimeBox To { get; } = new TimeBox("End time").Id("Propose.End");
    internal TextBox Comment { get; } internal RadioButton Decline { get; }
    readonly MeetingAvailability people;
    TimeSpan length;
    /// <summary>An end before the start belongs to the next day, as in the window of a meeting.</summary>
    TimeSpan Length => To.Value - From.Value + (To.Value < From.Value ? TimeSpan.FromDays(1) : TimeSpan.Zero);
    ProposeDialog(FrameWindow owner, CalendarBook book, CalendarEvent e, DateTime start, DateTime end) : base(owner, "Propose a new time", 600)
    {
        length = end > start && end - start < TimeSpan.FromDays(1) ? end - start : TimeSpan.FromMinutes(30);
        Put(Wrapped($"“{CalendarBook.TitleOf(e)}” is planned for {book.When(book.Place(e))}. Your proposal goes to {e.Organizer.Display}.", "Ink", Type.Body));
        Day = MeetingForms.Date("Day", start.Date, book.Week).Id("Propose.Day"); From.Value = start.TimeOfDay; To.Value = (start + length).TimeOfDay;
        // The day and the times go to a second line where the text is large, like the same row of the event window.
        var dash = LabelText("to", "Sub", Type.Secondary); dash.Margin = new(0, 0, Space.X2, 0); var later = LabelText("the next day", "Sub", Type.Secondary).Id("Propose.NextDay"); var when = new WrapPanel(); foreach (var c in new FrameworkElement[] { Day, From, Line(dash, To), later }) { c.Margin = new(0, 0, Space.X2, Space.X2); when.Children.Add(c); } Put(when, Space.X4);
        people = Put(new MeetingAvailability(book) { Margin = new(0) }, Space.X1);
        people.Picked += (a, _) => { Day.SelectedDate = a.Date; From.Value = a.TimeOfDay; To.Value = (a + length).TimeOfDay; Ask(); };
        void Ask() { later.Show(To.Value < From.Value); if (Day.SelectedDate is { } d) people.Show(e.Account, [e.Organizer, .. e.Attendees.Where(a => !a.Resource).Select(a => a.Address)], d + From.Value, d + From.Value + length, book.Place(e)); }
        Day.SelectedDateChanged += (_, _) => Ask(); From.Changed += () => { To.Value = (DateTime.Today + From.Value + length).TimeOfDay; Ask(); }; To.Changed += () => { if (To.Value != From.Value) length = Length; Ask(); };
        var maybe = new RadioButton { Content = "Accept tentatively", IsChecked = true, GroupName = "propose", Margin = new(0, 0, Space.X5, 0) }.Named("Accept tentatively").Id("Propose.Tentative"); Decline = new RadioButton { Content = "Decline the current time", GroupName = "propose" }.Named("Decline the current time").Id("Propose.Decline"); var answers = new WrapPanel(); answers.Children.Add(maybe); answers.Children.Add(Decline); Put(answers, Space.X4);
        var label = Put(Tools.FieldLabel("Comment (optional)"), Space.X3); label.HorizontalAlignment = HorizontalAlignment.Left; Comment = Put(MeetingForms.Directed(MeetingForms.Lines("Comment").Id("Dialog.Comment")), Space.X1 + 2); Comment.MinHeight = 62;
        var error = Put(Wrapped("", "Problem", Type.Caption), Space.X1 + 2); void Right() => error.Text = "";
        // What was wrong is put right, so it isn't held against anybody any longer.
        Day.SelectedDateChanged += (_, _) => Right(); foreach (var box in new[] { From, To }) { box.Changed += Right; box.Righted += Right; }
        base.Add("Send proposal", 0, () =>
        {
            error.Text = Day.SelectedDate == null ? "Choose a day." : !From.Take() || !To.Take() ? "Enter times such as " + DayClock.Example + "." : To.Value == From.Value ? "The end has to be after the start." : "";
            return error.Text.Length == 0;
        }, true).IsDefault = false;
        base.Add("Cancel", -1);
        Loaded += (_, _) => { Ask(); From.Focus(); };
    }
    public static Proposal? Ask(FrameWindow owner, CalendarBook book, CalendarEvent e, DateTime start, DateTime end)
    {
        var d = MeetingForms.Hush(new ProposeDialog(owner, book, e, start, end));
        if (d.ShowDialog() != true) return null;
        var day = d.Day.SelectedDate!.Value.Date;
        return new(day + d.From.Value, day + d.From.Value + d.Length, d.Decline.IsChecked == true ? ResponseStatus.Declined : ResponseStatus.Tentative, d.Comment.Text.Trim() is { Length: > 0 } c ? c : null);
    }
}

/// <summary>How often an event repeats and when it stops.</summary>
sealed class RepeatDialog : ToolDialog
{
    /// <summary>"On" and "After" are as wide as each other, so the date and the count after them start at one edge.</summary>
    const double ChoiceColumn = 80;
    readonly ComboBox kind = new ComboBox { Width = 132, Height = Metric.Field }.Named("Repeat").Id("Repeat.Kind"), monthly = new ComboBox { MinWidth = 220, Height = Metric.Field }.Named("On").Id("Repeat.On");
    readonly TextBox every = new TextBox { Width = 56, Height = Metric.Field, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center }.Named("Interval").Id("Repeat.Every"), times = new TextBox { Width = 60, Height = Metric.Field, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center }.Named("Number of times").Id("Repeat.Count");
    readonly TextBlock unit = LabelText("", "Ink", Type.Body), summary = Wrapped("", "Sub", Type.Secondary), error = Wrapped("", "Problem", Type.Caption);
    readonly WrapPanel days = new(); readonly StackPanel onRow = Line();
    readonly RadioButton never = new RadioButton { Content = "Never", GroupName = "ends" }.Named("Never ends").Id("Repeat.Never"), by = new RadioButton { Content = "On", GroupName = "ends", Width = ChoiceColumn }.Named("Ends on a date").Id("Repeat.By"), after = new RadioButton { Content = "After", GroupName = "ends", Width = ChoiceColumn }.Named("Ends after a number of times").Id("Repeat.After");
    readonly DatePicker until;
    readonly DateTime start; readonly DayOfWeek first;
    internal ComboBox Kind => kind; internal TextBox Every => every; internal TextBox Times => times; internal RadioButton By => by; internal RadioButton After => after; internal DatePicker Until => until; internal ComboBox On => monthly;
    internal System.Windows.Controls.Primitives.ToggleButton DayButton(DayOfWeek d) => days.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().First(b => (DayOfWeek)b.Tag == d);
    Repeat result;

    RepeatDialog(FrameWindow owner, Repeat now, DateTime start, WeekShape week) : base(owner, "Repeat", 520)
    {
        this.start = start; first = week.First; result = now; var names = CultureInfo.CurrentCulture.DateTimeFormat; bool blank = now.Kind == RepeatKind.None || now.Foreign != null;
        foreach (var k in new[] { "Daily", "Weekly", "Monthly", "Yearly" }) kind.Items.Add(k);
        kind.SelectedIndex = blank ? 1 : (int)now.Kind - 1; every.Text = now.Every.ToString(CultureInfo.CurrentCulture);
        var word = LabelText("every"); word.Margin = new(Space.X3, 0, Space.X3, 0); unit.Margin = new(Space.X3, 0, 0, 0); Put(Line(kind, word, every, unit));
        for (int i = 0; i < 7; i++)
        {
            var d = (DayOfWeek)(((int)week.First + i) % 7); var b = new System.Windows.Controls.Primitives.ToggleButton { Content = names.GetAbbreviatedDayName(d), Tag = d, Style = (Style)Application.Current.FindResource("Choice"), MinWidth = 56, Height = Metric.Field, Margin = new(0, 0, Space.X2, Space.X2), IsChecked = blank || now.Kind != RepeatKind.Weekly ? d == start.DayOfWeek : now.Days.Contains(d) }.Named(names.GetDayName(d)).Id("Repeat." + d);
            b.Click += (_, _) => Tell(); days.Children.Add(b);
        }
        var on = LabelText("on"); on.Margin = new(0, 0, Space.X3, 0); onRow.Children.Add(on); onRow.Children.Add(monthly); Put(days, Space.X4); Put(onRow, Space.X4);
        var ends = Put(Tools.FieldLabel("Ends"), Space.X5); ends.HorizontalAlignment = HorizontalAlignment.Left;
        until = MeetingForms.Date("Last date", now.Until ?? start.Date.AddMonths(now.Kind == RepeatKind.Yearly ? 36 : 3), week).Id("Repeat.Until"); times.Text = (now.Count ?? 10).ToString(CultureInfo.CurrentCulture); var word2 = LabelText("times"); word2.Margin = new(Space.X3, 0, 0, 0);
        Put(never, Space.X2); Put(Line(by, until), Space.X3); Put(Line(after, times, word2), Space.X3);
        (now.Count != null ? after : now.Until != null ? by : never).IsChecked = true;
        Put(summary, Space.X4); Put(error, Space.X1); summary.MinHeight = Space.X5;
        kind.SelectionChanged += (_, _) => Fields(); every.TextChanged += (_, _) => { Fields(false); }; monthly.SelectionChanged += (_, _) => Tell(); times.TextChanged += (_, _) => { if (IsLoaded) after.IsChecked = true; Tell(); }; until.SelectedDateChanged += (_, _) => { if (IsLoaded) by.IsChecked = true; Tell(); };
        foreach (var r in new[] { never, by, after }) r.Checked += (_, _) => Tell();
        Add("Set", 1, () => { var next = Read(out var why); error.Text = why ?? ""; if (next != null) result = next; return next != null; }, true);
        if (now.Kind != RepeatKind.None) Add("Don't repeat", 2, () => { result = Repeat.Never; return true; });
        Add("Cancel", -1); Fields(true, now);
    }
    void Fields(bool refill = true, Repeat? now = null)
    {
        var k = (RepeatKind)(kind.SelectedIndex + 1); bool one = every.Text.Trim() is "1" or "١"; unit.Text = k switch { RepeatKind.Daily => one ? "day" : "days", RepeatKind.Weekly => one ? "week" : "weeks", RepeatKind.Monthly => one ? "month" : "months", _ => one ? "year" : "years" };
        days.Show(k == RepeatKind.Weekly); onRow.Show(k is RepeatKind.Monthly or RepeatKind.Yearly);
        if (refill && k is RepeatKind.Monthly or RepeatKind.Yearly)
        {
            monthly.Items.Clear(); int nth = (start.Day - 1) / 7 + 1; bool last = start.AddDays(7).Month != start.Month;
            var basis = new Repeat { Kind = k, Month = k == RepeatKind.Yearly ? start.Month : 0 };
            var choices = new List<Repeat> { basis with { MonthDay = start.Day } }; if (nth <= 4) choices.Add(basis with { Ordinal = nth, Days = [start.DayOfWeek] }); if (last) choices.Add(basis with { Ordinal = -1, Days = [start.DayOfWeek] });
            var kept = now is { Foreign: null } && now.Kind == k ? now with { Every = 1, Until = null, Count = null } : null; if (kept != null && !choices.Any(c => c.Same(kept))) choices.Insert(0, kept);
            foreach (var c in choices) monthly.Items.Add(new ComboBoxItem { Content = c.Describe() is var s && s.IndexOf(" on ", StringComparison.Ordinal) is > 0 and var at ? s[(at + 4)..] : s, Tag = c });
            monthly.SelectedIndex = kept != null ? choices.FindIndex(c => c.Same(kept)) : 0;
        }
        Tell();
    }
    void Tell() { if (kind.SelectedIndex < 0) return; summary.Text = Read(out _)?.Describe() ?? ""; error.Text = ""; }
    Repeat? Read(out string? why)
    {
        why = null; var k = (RepeatKind)(kind.SelectedIndex + 1);
        if (!int.TryParse(every.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int n) || n is < 1 or > 99) { why = "Enter how often it repeats, from 1 to 99."; return null; }
        var next = k switch
        {
            RepeatKind.Daily => new Repeat { Kind = k }, RepeatKind.Weekly => new Repeat { Kind = k, Days = days.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Where(b => b.IsChecked == true).Select(b => (DayOfWeek)b.Tag).Order().ToList() },
            _ => (monthly.SelectedItem as ComboBoxItem)?.Tag as Repeat ?? new Repeat { Kind = k, MonthDay = start.Day, Month = k == RepeatKind.Yearly ? start.Month : 0 }
        } with { Every = n };
        if (k == RepeatKind.Weekly && next.Days.Count == 0) { why = "Choose at least one day."; return null; }
        if (k == RepeatKind.Weekly && n > 1 && next.Days.Count > 1) next = next with { WeekStart = first };
        if (after.IsChecked == true) { if (!int.TryParse(times.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int c) || c is < 1 or > 999) { why = "Enter how many times it happens, from 1 to 999."; return null; } next = next with { Count = c }; }
        if (by.IsChecked == true) { if (until.SelectedDate is not { } last || last < start.Date) { why = "The last date has to be after the first event."; return null; } next = next with { Until = last.Date }; }
        return next;
    }
    /// <summary>Null when the user backed out.</summary>
    public static Repeat? Ask(FrameWindow owner, Repeat now, DateTime start, WeekShape week)
    {
        var d = MeetingForms.Hush(new RepeatDialog(owner, now, start, week));
        return d.ShowDialog() == true ? d.result : null;
    }
}

/// <summary>Every time zone Windows knows, found by city, country or offset.</summary>
static class ZoneDialog
{
    /// <summary>Grows with the text size and scrolls on a low screen, as the other forms of a meeting do.</summary>
    sealed class ZoneForm(FrameWindow owner) : ToolDialog(owner, "Time zone", 460);
    static readonly string[] common = ["Asia/Dubai", "Asia/Riyadh", "Europe/London", "Europe/Paris", "Africa/Cairo", "Asia/Beirut", "Europe/Istanbul", "Asia/Karachi", "Asia/Kolkata", "Asia/Singapore", "America/New_York", "America/Los_Angeles", "UTC"];
    public static IEnumerable<TimeZoneInfo> Common(params TimeZoneInfo[] first) => first.Concat(common.Select(CalendarTime.Zone).OfType<TimeZoneInfo>()).DistinctBy(CalendarTime.Iana);
    public static TimeZoneInfo? Ask(FrameWindow owner, DateTimeOffset when)
    {
        var d = MeetingForms.Hush(new ZoneForm(owner)); var filter = d.Put(new TextBox { Padding = Tools.FieldPad, MinHeight = Metric.Field }.Named("Find a city or country").Id("Zone.Find"));
        var list = d.Put(new ListBox { Height = 320, BorderThickness = new(0), Background = Brushes.Transparent, ItemContainerStyle = (Style)Application.Current.FindResource("Suggestion") }.Named("Time zones"), Space.X3);
        var all = Common().Concat(TimeZoneInfo.GetSystemTimeZones().OrderBy(z => z.GetUtcOffset(when))).DistinctBy(CalendarTime.Iana).Select(z => (Zone: z, Text: CalendarTime.Label(z, when), Detail: z.DisplayName)).ToList();
        void Fill()
        {
            list.Items.Clear(); var text = filter.Text.Trim();
            foreach (var z in all.Where(z => z.Text.Contains(text, StringComparison.CurrentCultureIgnoreCase) || z.Detail.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
            {
                var stack = new StackPanel { Margin = new(Space.X2, Space.X1 + 2, Space.X2, Space.X1 + 2) }; stack.Children.Add(LabelText(z.Text)); stack.Children.Add(LabelText(z.Detail, "Sub", Type.Caption));
                list.Items.Add(new ListBoxItem { Content = stack, Tag = z.Zone, Style = (Style)Application.Current.FindResource("Suggestion") }.Named(z.Text));
            }
            list.SelectedIndex = list.Items.Count > 0 ? 0 : -1;
        }
        filter.TextChanged += (_, _) => Fill(); Fill();
        filter.PreviewKeyDown += (_, e) => { int by = e.Key == Key.Down ? 1 : e.Key == Key.Up ? -1 : 0; if (by == 0 || list.Items.Count == 0) return; list.SelectedIndex = Math.Clamp(list.SelectedIndex + by, 0, list.Items.Count - 1); list.ScrollIntoView(list.SelectedItem); e.Handled = true; };
        d.Add("Use this zone", 1, () => list.SelectedItem != null, true); d.Add("Cancel", -1); d.Loaded += (_, _) => filter.Focus();
        return d.ShowDialog() == true ? (list.SelectedItem as ListBoxItem)?.Tag as TimeZoneInfo : null;
    }
}
