using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Controls.Primitives;
using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>One appointment or meeting. The organiser edits everything, an attendee answers and keeps their own reminder, show as and privacy.</summary>
public sealed partial class MeetingWindow : FrameWindow
{
    static readonly (string Text, int? Minutes)[] reminders = [("None", null), ("At the start", 0), ("5 minutes before", 5), ("10 minutes before", 10), ("15 minutes before", 15), ("30 minutes before", 30), ("1 hour before", 60), ("2 hours before", 120), ("1 day before", 1440), ("2 days before", 2880), ("1 week before", 10080)];
    readonly CalendarBook book; readonly SeriesScope scope; readonly bool mine, fresh; readonly Guid id;
    public Guid Id => id;
    CalendarEvent before; Repeat repeat; TimeZoneInfo zone; string? link; string html;
    /// <summary>The names of the fields stand in one column, in the form and in what an attendee reads.</summary>
    const double LabelColumn = 96, LeastDescription = 56, SendWide = 84;
    readonly TextBlock caption, sendText = LabelText("Save", "OnAccent", Type.Body, true), zoneText = LabelText("", "Ink", Type.Secondary), repeatText = LabelText("", "Ink", Type.Body), otherZone = Wrapped("", "Sub", Type.Secondary), state = LabelText("", "Sub", Type.Secondary), linkText = LabelText("", "Accent", Type.Body), onlineText = LabelText("", "Ink", Type.Body, true), sendIcon = Symbol(Icons.Sent, "OnAccent", 20), onlineIcon = Symbol(Icons.Video, "Accent"), calendarText = LabelText("");
    readonly Button send, zoneButton, repeatButton, linkButton, removeLink, showOptional, showRooms, calendarButton;
    readonly TextBox title = new(), place = new();
    readonly RecipientBox required, optional, rooms;
    readonly DatePicker from, until; readonly TimeBox start = new TimeBox("Start time").Id("Event.Start"), end = new TimeBox("End time").Id("Event.End");
    readonly CheckBox allDay = new CheckBox { Content = "All day", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center }.Id("Event.AllDay"), hidden = new CheckBox { Content = "Private", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center }.Id("Event.Private");
    readonly ComboBox reminder = new ComboBox { Width = 184, Height = Metric.Field }.Named("Reminder").Id("Event.Reminder"), showAs = new ComboBox { Width = 160, Height = Metric.Field }.Named("Show as").Id("Event.ShowAs");
    readonly StackPanel form = new() { Margin = new(Space.X6, Space.X1, Space.X6, Space.X4) }, bars = new(); readonly ScrollViewer scroll; readonly WrapPanel tools = new() { Margin = new(Space.X4, Space.X3, Space.X4, Space.X1) }; readonly FrameworkElement crown;
    readonly DockPanel optionalRow, roomsRow, peopleRow, availabilityRow, linkRow; readonly MeetingAvailability availability;
    readonly Grid titleLine = new(); readonly Border paper = new(); readonly DockPanel page = new();
    readonly MailEditorView? editor; readonly MailReaderView? reader;
    readonly DispatcherTimer keep = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Dictionary<string, (byte[] Bytes, string Type)> pictures = [];
    bool filling = true, dirty, busy, closing, leaving, showOptionalRow, showRoomsRow, gone, bodyTouched;
    TimeSpan length;
    /// <summary>How far the occurrence that is judged lies after the date in the form, for a series that began long ago.</summary>
    TimeSpan ahead;

    internal TextBox TitleBox => title; internal TextBox PlaceBox => place; internal RecipientBox Required => required; internal RecipientBox Optional => optional; internal DatePicker StartDay => from; internal DatePicker EndDay => until; internal TimeBox StartTime => start; internal TimeBox EndTime => end;
    internal CheckBox AllDay => allDay; internal CheckBox PrivateBox => hidden; internal ComboBox ReminderBox => reminder; internal ComboBox ShowAsBox => showAs; internal Button SendButton => send; internal string SendLabel => sendText.Text; internal Button LinkButton => linkButton; internal MeetingAvailability Availability => availability; internal string OtherZoneText => otherZone.Text;
    internal MailEditorView? Editor => editor; internal MailReaderView? Reader => reader; internal bool Dirty => dirty; internal StackPanel Bars => bars; internal string RepeatText => repeatText.Text; internal string? Link => link; internal bool Mine => mine; internal string CaptionText => caption.Text;
    internal Repeat Pattern { get => repeat; set { repeat = value; Follow(); Reflect(); Touch(); } }
    internal TimeZoneInfo Zone { get => zone; set { zone = value; Reflect(); Touch(); } }
    /// <summary>The description has loaded and can be typed in.</summary>
    internal bool Ready { get; private set; }

    public static MeetingWindow Open(FrameWindow owner, CalendarEvent e, SeriesScope scope, UnsavedEvent? unsaved = null, Guid? id = null, bool draft = false)
    {
        var desk = owner.Desk; if (id is { } known && desk.Windows.OfType<MeetingWindow>().FirstOrDefault(w => w.id == known) is { } same) { MeetingForms.Front(same); return same; }
        if (e.Uid.Length > 0 && desk.Windows.OfType<MeetingWindow>().FirstOrDefault(w => EventKey.Of(w.before) == EventKey.Of(e) && w.scope == scope) is { } open) { MeetingForms.Front(open); return open; }
        var window = MeetingForms.Hush(new MeetingWindow(desk, e, scope, unsaved, id, draft)); window.Show(); return window;
    }

    MeetingWindow(Desk desk, CalendarEvent e, SeriesScope scope, UnsavedEvent? unsaved, Guid? id, bool draft) : base(desk, "Event", 860, 820, 520, 420)
    {
        book = CalendarBook.For(desk); drafted = id is { } kept && book.Drafts.Any(d => d.Id == kept); this.scope = scope; this.id = id ?? Guid.NewGuid(); before = unsaved?.Before ?? e; fresh = before.Uid.Length == 0; mine = fresh || CalendarBook.Mine(before) && !before.Cancelled; desk.Windows.Add(this);
        var now = unsaved?.Now ?? e; zone = CalendarTime.Zone(now.TimeZone) ?? book.Zone; repeat = Repeat.Read(now.RecurrenceRule, CalendarTime.In(now.Start, zone).DateTime, zone); link = now.OnlineMeetingUrl; html = now.BodyHtml;
        (hide, asks, offers, categories) = (now.HideAttendees, now.RequestResponses, now.AllowProposals, now.Categories); TakeFiles(now, unsaved);
        caption = Caption("Event", Icons.Calendar);
        string? why = book.Obstacle;

        // Actions. Each brings its own gap to the left and below, so a second line of them at a narrow width keeps the same spacing.
        T After<T>(T c) where T : FrameworkElement { c.Margin = new(Space.X2, 0, 0, 0); return c; }
        T Placed<T>(T b) where T : FrameworkElement { b.Margin = new(Space.X2, 0, 0, Space.X1); b.MinHeight = Metric.Command; tools.Children.Add(b); return b; }
        // The organiser has the tall Send of a new email, in the column of the names of the fields. Somebody invited saves only a reminder or a category, which is a small thing.
        if (mine)
        {
            sendIcon.HorizontalAlignment = sendText.HorizontalAlignment = HorizontalAlignment.Center; sendText.TextAlignment = TextAlignment.Center; sendText.TextWrapping = TextWrapping.Wrap; sendText.TextTrimming = TextTrimming.None; sendText.Margin = new(0, Space.X1, 0, 0);
            send = Btn("Save", Stack(sendIcon, sendText), () => _ = SaveAsync(), "Part").Id("Event.Send"); send.Padding = new(Space.X1, Space.X2, Space.X1, Space.X2); send.Resources["ControlRadius"] = new CornerRadius(Pref.Rounded ? 14 : 5);
        }
        else { send = Btn("Save", sendText, () => _ = SaveAsync(), "Primary").Id("Event.Send"); send.MinWidth = 88; }
        send.IsEnabled = why == null; ToolTipService.SetShowOnDisabled(send, true); send.ToolTip = why;
        void Tip(string name, string glyph, Action run, string? button = null) { var b = Tool(name, glyph, run, name).Id("Event." + (button ?? name)); b.ToolTip = why; b.IsEnabled = why == null; ToolTipService.SetShowOnDisabled(b, true); Placed(b); }
        linkButton = Btn("Add online meeting", Line(onlineIcon, After(onlineText)), Online).Id("Event.AddLink"); linkButton.Padding = new(Space.X3, 0, Space.X3, 0);
        if (mine) Placed(linkButton); else if (!before.Cancelled) Placed(send);
        if (!mine && !before.Cancelled)
        {
            foreach (var b in MeetingBar.Answers(before.MyResponse, before.RequestResponses, why, (r, mode) => _ = AnswerAsync(r, mode))) Placed(b);
            if (before.AllowProposals) Tip("Propose new time", Icons.Clock, () => _ = ProposeAsync(), "Propose");
        }
        if (mine && book.Of(before.Account)?.LargestFile > 0) Tip("Attach files", Icons.Attach, OfferFiles, "Attach");
        if (mine && OptionsMenu().Any()) { Tip("Options", Icons.Settings, () => Pop(ToolOf("Options"), OptionsMenu()), "Options"); }
        if (fresh) { Tip("Save draft", Icons.Edit, () => _ = SaveDraftAsync(), "SaveDraft"); ToolOf("SaveDraft").ToolTip = "Save a draft. Nobody is invited."; }
        if (!fresh && book.Forwards(before)) { var b = Tool("Forward", MailIcons.Forward(Metric.Glyph), () => _ = ForwardAsync(), "Forward").Id("Event.Forward"); b.IsEnabled = why == null; b.ToolTip = why ?? "Forward the invitation"; ToolTipService.SetShowOnDisabled(b, true); Placed(b); }
        if (mine && Writable) { var b = Tool(MessageLabel(before), Icons.Mail, () => _ = book.MessageAsync(this, before), "Message").Id("Event.Message"); Placed(b); }
        if (!fresh) Tip(before.Cancelled ? "Remove from calendar" : mine && before.Attendees.Count > 0 ? "Cancel meeting" : "Delete", before.Cancelled || !(mine && before.Attendees.Count > 0) ? Icons.Delete : Icons.Close, () => _ = DeleteAsync(), "Delete");
        if (!fresh) ToolOf("Delete").Red();
        if (now.OnlineMeetingUrl is { } url && !fresh) { var b = Tool("Join", Icons.Video, () => Links.Open(this, url), "Join").Id("Event.Join"); b.ToolTip = url; Placed(b); }
        if (!mine && MoreMenu().Any()) Placed(Tool("More", Icons.More, () => Pop(ToolOf("More"), MoreMenu())).Id("Event.More"));
        state.Margin = new(Space.X4, 0, 0, Space.X1); state.Id("Event.State"); tools.Children.Add(state);
        if (mine)
        {
            // Send stands beside the tools and the title, as tall as both. The title stays in sight while the form scrolls.
            var ground = new Border { IsHitTestVisible = false, CornerRadius = new(Pref.Rounded ? 14 : 5) }.Tint("AccentFill"); var piece = new Grid { Width = SendWide, Margin = new(0, 0, LabelColumn - SendWide, 0) }; piece.Children.Add(ground); piece.Children.Add(send);
            send.IsEnabledChanged += (_, _) => piece.Opacity = send.IsEnabled ? 1 : .38; piece.Opacity = send.IsEnabled ? 1 : .38;
            tools.Margin = new(-Space.X2, 0, 0, 0); var beside = new StackPanel(); beside.Children.Add(tools); beside.Children.Add(titleLine);
            var head = new DockPanel { Margin = new(Space.X6, Space.X3, Space.X6, Space.X1) }; head.DockIn(piece); head.DockIn(beside); crown = head;
        }
        else crown = tools;
        page.DockIn(crown, Dock.Top); page.DockIn(bars, Dock.Top);

        // Fields
        DockPanel Row(string label, FrameworkElement field, FrameworkElement? extra = null, double top = Space.X1, double lift = 0, DockPanel? into = null)
        {
            var line = new DockPanel { Margin = new(0, top, 0, 0) }; var name = LabelText(label, "Sub", Type.Secondary); name.Width = LabelColumn; if (lift > 0) { name.VerticalAlignment = VerticalAlignment.Top; name.Margin = new(0, lift, 0, 0); } line.DockIn(name);
            // Tab goes the way the children stand: into the field first, and only then to what stands at its end.
            if (extra != null) { var both = new Grid(); both.ColumnDefinitions.Add(new()); both.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); both.Children.Add(field); both.Children.Add(extra.At(0, 1)); line.DockIn(both); } else line.DockIn(field); if (into == null) form.Children.Add(line); else into.DockIn(line, Dock.Top); return line;
        }
        // Names may take several rows. What stands beside them stays level with the first.
        static void Level(RecipientBox box, params FrameworkElement[] beside)
        {
            void Place() { foreach (var b in beside) { double top = Math.Max(0, Math.Round(box.Middle - b.ActualHeight / 2)); if (b.ActualHeight > 0 && Math.Abs(b.Margin.Top - top) >= 1) b.Margin = b.Margin with { Top = top }; } }
            box.SizeChanged += (_, _) => Place(); foreach (var b in beside) { b.VerticalAlignment = VerticalAlignment.Top; b.SizeChanged += (_, _) => Place(); }
        }
        // The label of a row whose controls may wrap stands beside the first line of them.
        double lifted = (Metric.Field - Space.X4) / 2 - 1;
        Border Under(TextBox box, string name, string automation)
        {
            box.Bare(); box.MinHeight = Metric.Command; box.Named(name).Id(automation); box.SetResourceReference(ForegroundProperty, "Ink"); box.SetResourceReference(TextBoxBase.CaretBrushProperty, "Ink"); MeetingForms.Directed(box); box.TextChanged += (_, _) => Touch(); box.VerticalContentAlignment = VerticalAlignment.Center;
            var line = new Border { Child = box, BorderThickness = new(0, 0, 0, 1) }; line.SetResourceReference(Border.BorderBrushProperty, "Line"); return line;
        }
        Button ToolOf(string name) => tools.Children.OfType<Button>().First(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Event." + name);
        RecipientBox People(string label) { var b = new RecipientBox(desk, label) { Account = now.Account }; b.Changed += () => { Touch(); Ask(); }; b.Group = () => [required!, optional!, rooms!]; return b; }
        required = People("Required"); optional = People("Optional"); rooms = People("Rooms"); availability = new MeetingAvailability(book) { Margin = new(0, Space.X2, 0, Space.X1) };
        from = MeetingForms.Date("Start date", DateTime.Today, book.Week).Id("Event.StartDay"); until = MeetingForms.Date("End date", DateTime.Today, book.Week).Id("Event.EndDay");
        zoneButton = Btn("Time zone", Line(Symbol(Icons.Globe, "Sub"), After(zoneText), Tools.Drop()), ZoneMenu).Id("Event.Zone");
        repeatButton = Btn("Repeat", Line(Symbol(Icons.Repeat, "Sub"), After(repeatText)), AskRepeat).Id("Event.Repeat");
        removeLink = IconButton("Remove the link", Icons.Close, () => { link = null; Reflect(); Touch(); }, "Sub", Type.Caption).Id("Event.RemoveLink");
        showOptional = Btn("Add optional attendees", LabelText("Optional", "Sub", Type.Secondary), () => { showOptionalRow = true; Reflect(); optional.Focus(true); }).Id("Event.ShowOptional");
        showRooms = Btn("Add rooms", LabelText("Rooms", "Sub", Type.Secondary), () => { showRoomsRow = true; Reflect(); rooms.Focus(true); }).Id("Event.ShowRooms");
        calendarButton = Btn("Calendar", Line(calendarText, Tools.Drop()), () => Pop(calendarButton!, book.Accounts.Select(a => Option(a.Name, () => { before = before with { Account = a.Id }; required.Account = optional.Account = rooms.Account = a.Id; Reflect(); Touch(); Ask(); }, check: a.Id == before.Account)))).Id("Event.Calendar");
        // These read as values of the form, so their text starts where the text of a field starts: each is pulled left by its own padding and edge.
        double pull = -Space.X2 - 1;
        foreach (var b in new[] { zoneButton, repeatButton, calendarButton }) { b.Padding = new(Space.X2, 0, Space.X2, 0); b.MinHeight = Metric.Field; b.HorizontalAlignment = HorizontalAlignment.Left; b.ToolTip = null; b.VerticalAlignment = VerticalAlignment.Center; }
        zoneButton.Named("Time zone"); foreach (var (text, _) in reminders) reminder.Items.Add(text); foreach (var s in Enum.GetValues<BusyStatus>()) showAs.Items.Add(EventBlock.ShowAs(s));

        if (mine)
        {
            title.FontSize = Type.Subject; title.FontFamily = Type.For(Type.Subject); title.FontWeight = FontWeights.SemiBold; var hint = LabelText("Add a title", "Sub", Type.Subject); hint.IsHitTestVisible = false; hint.Margin = new(2, 0, 0, 0);
            titleLine.Children.Add(Under(title, "Title", "Event.Title")); titleLine.Children.Add(hint); title.MinHeight = Metric.Command + Space.X1; title.TextChanged += (_, _) => hint.Show(title.Text.Length == 0);
            var more = Line(showOptional, showRooms); peopleRow = Row("Required", required, more); optionalRow = Row("Optional", optional); roomsRow = Row("Rooms", rooms); Level(required, (FrameworkElement)peopleRow.Children[0], more); Level(optional, (FrameworkElement)optionalRow.Children[0]); Level(rooms, (FrameworkElement)roomsRow.Children[0]); notes.Margin = new(LabelColumn, Space.X1, 0, 0); notes.Id("Event.Notes"); form.Children.Add(notes); availabilityRow = Row("", availability);
            if (before.Attendees.Count > 0) { Row("Responses", responses, null, Space.X2, lifted); ShowResponses(); }
            var when = new WrapPanel(); var dash = LabelText("to", "Sub", Type.Secondary); foreach (var c in new FrameworkElement[] { from, start, dash, end, until }) c.Margin = new(0, 0, Space.X2, Space.X2); allDay.Margin = new(Space.X2, 0, Space.X3, Space.X2); zoneButton.Margin = new(0, 0, 0, Space.X2);
            foreach (var c in new UIElement[] { from, start, dash, end, until, allDay, zoneButton }) when.Children.Add(c);
            Row("When", when, null, Space.X3, lifted); otherZone.Margin = new(LabelColumn, -2, 0, Space.X1); form.Children.Add(otherZone);
            repeatButton.Margin = new(pull, 0, 0, 0); Row("Repeat", repeatButton, null, 0); if (scope == SeriesScope.ThisOccurrence) { repeatButton.IsEnabled = false; }
            Row("Location", Under(place, "Location", "Event.Place"));
            linkText.Id("Event.Link"); linkRow = Row("Online", linkText, removeLink, Space.X2);
        }
        else
        {
            peopleRow = optionalRow = roomsRow = availabilityRow = linkRow = new DockPanel(); Facts();
        }
        var own = new WrapPanel(); FrameworkElement Pair(string label, FrameworkElement field) { var l = LabelText(label, "Sub", Type.Secondary); l.Margin = new(0, 0, Space.X2, 0); var p = Line(l, field); p.Margin = new(0, 0, Space.X5, Space.X2); return p; }
        reminder.Margin = new(0, 0, Space.X5, Space.X2); own.Children.Add(reminder); own.Children.Add(Pair("Show as", showAs)); hidden.Margin = new(0, 0, Space.X5, Space.X2); own.Children.Add(hidden); tags.Margin = new(0, 0, 0, Space.X2); tags.Id("Event.Categories"); own.Children.Add(tags);
        if (!before.Cancelled) Row("Reminder", own, null, Space.X3, lifted);
        if (fresh && book.Accounts.Count > 1) { calendarButton.Margin = new(pull, 0, 0, 0); Row("Calendar", calendarButton, null, 0); }
        scroll = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        // The files stay in sight however long the form is, as they do on a message.
        page.DockIn(scroll, Dock.Top); strip = new AttachmentStrip(desk, this); stripRow = Row("Files", Stack(strip, arriving), null, 0, lifted, page); stripRow.Margin = new(Space.X6, 0, Space.X6, Space.X3); page.DockIn(Rule(), Dock.Top);

        // Description
        if (mine)
        {
            editor = new MailEditorView(desk.Surface).Named("Description").Id("Event.Body"); editor.WebPicture = MessagePictures.Written(desk.Work, () => Task.FromResult(Pref.AutoPictures)); page.DockIn(editor); WritingTools.Equip(editor, desk, this); WritingTools.Mentions(editor, required, optional);
            editor.CleanPaste = text => desk.Work.Formats.CleanPaste(text, desk.Pref.Paste);
            editor.ImagePasted = image => { string cid = Guid.NewGuid().ToString("N")[..16] + "@correspo.invalid"; pictures[cid] = (image.Bytes, image.ContentType); return Task.FromResult(cid); };
            editor.Changed += () => { bodyTouched = true; Touch(); }; editor.Returned += back => { if (!gone && bodyTouched) Block(back ? MailEditorView.Torn : MailEditorView.Stuck); }; editor.FilesDropped += paths => _ = AttachAsync(paths); editor.LinkActivated += uri => Dispatcher.InvokeAsync(() => Links.Open(this, uri)); editor.SurfaceKey += (_, a) => { if (Press(a.Key, a.Modifiers)) a.Handled = true; };
        }
        else
        {
            reader = new MailReaderView(desk.Surface); page.DockIn(reader); reader.LinkActivated += uri => Dispatcher.InvokeAsync(() => Links.Open(this, uri)); reader.SurfaceKey += (_, a) => { if (Press(a.Key, a.Modifiers)) a.Handled = true; };
        }
        paper.Child = page; paper.Tint("Paper"); Root.DockIn(paper);
        Fill(now, unsaved); if (mine) TakeDrops();

        from.SelectedDateChanged += (_, _) => Moved(from); until.SelectedDateChanged += (_, _) => Moved(until); start.Changed += () => Moved(start); end.Changed += () => Moved(end);
        void Whole(object _, RoutedEventArgs __) { if (filling) return; if (allDay.IsChecked == true) { showAs.SelectedIndex = (int)BusyStatus.Free; reminder.SelectedIndex = 0; } else { var (a, b) = book.Suggested(from.SelectedDate); filling = true; start.Value = a.TimeOfDay; end.Value = b.TimeOfDay; until.SelectedDate = from.SelectedDate; filling = false; length = b - a; showAs.SelectedIndex = (int)BusyStatus.Busy; if (reminder.SelectedIndex == 0) reminder.SelectedIndex = 4; } Reflect(); Touch(); Ask(); }
        allDay.Checked += Whole; allDay.Unchecked += Whole; hidden.Click += (_, _) => Touch(); reminder.SelectionChanged += (_, _) => Touch(); showAs.SelectionChanged += (_, _) => Touch();
        availability.Picked += (a, b) => { (a, b) = (a - ahead, b - ahead); var home = CalendarTime.At(a, book.Zone); Set(CalendarTime.In(home, zone).DateTime, CalendarTime.In(CalendarTime.At(b, book.Zone), zone).DateTime); Touch(); };
        keep.Tick += (_, _) => { keep.Stop(); _ = KeepAsync(); };
        PreviewKeyDown += (_, a) => { if (MailEditorView.Wrote(a)) return; if (Press(a.Key == Key.System ? a.SystemKey : a.Key, Keyboard.Modifiers)) a.Handled = true; };
        // The page and not the window: the title bar above it changes height with the density and the text size while the window keeps its own.
        page.SizeChanged += (_, _) => Fit(); bars.SizeChanged += (_, _) => Fit(); crown.SizeChanged += (_, _) => Fit(); form.SizeChanged += (_, _) => Fit(); stripRow.SizeChanged += (_, _) => Fit();
        Loaded += (_, _) => { _ = LoadBodyAsync(); _ = LoadFilesAsync(); Ask(); if (mine && title.Text.Length == 0) title.Focus(); else if (!mine) scroll.MoveFocus(new(FocusNavigationDirection.First)); };
        Closing += OnClosing;
        Closed += (_, _) => { gone = true; keep.Stop(); desk.Windows.Remove(this); editor?.Dispose(); reader?.Dispose(); };
        filling = false; dirty = unsaved != null && !draft; Reflect();
        var since = new Decorator(); if (dirty || drafted && !fresh) bars.Children.Add(since);
        if (dirty) since.Timed(() => since.Child = ReaderView.Bar("\uE81C", $"These are your unsaved changes from {Stamp(unsaved!.At)}.", false), true);
        else if (drafted && !fresh) since.Timed(() => since.Child = ReaderView.Bar("\uE81C", $"These are your changes from {Stamp(unsaved!.At)}, kept on this PC and not sent.", false, ("Discard them", () => _ = StartOverAsync())), true);
        page.Timed(() => { if (gone) return; Reflect(); ShowResponses(); });
    }

    // ---- Filling -----------------------------------------------------------------------------------------------------

    void Fill(CalendarEvent e, UnsavedEvent? unsaved)
    {
        title.Text = e.Title; place.Text = e.Location; required.Set(e.Attendees.Where(a => !a.Optional && !a.Resource).Select(a => a.Address).ToList(), unsaved?.Required ?? ""); optional.Set(e.Attendees.Where(a => a.Optional && !a.Resource).Select(a => a.Address).ToList(), unsaved?.Optional ?? ""); rooms.Set(e.Attendees.Where(a => a.Resource).Select(a => a.Address).ToList(), unsaved?.Rooms ?? "");
        var (a, b) = CalendarTime.Wall(e, zone); allDay.IsChecked = e.AllDay; from.SelectedDate = a.Date; start.Value = e.AllDay ? TimeSpan.FromHours(9) : a.TimeOfDay; until.SelectedDate = e.AllDay ? b.Date.AddDays(-1) : b.Date; end.Value = e.AllDay ? TimeSpan.FromHours(9.5) : b.TimeOfDay; length = b - a;
        if (reminders.All(r => r.Minutes != e.ReminderMinutes)) { reminder.Items.Add(CalendarTime.Length(TimeSpan.FromMinutes(e.ReminderMinutes!.Value)) + " before"); reminder.SelectedIndex = reminder.Items.Count - 1; } else reminder.SelectedIndex = Array.FindIndex(reminders, r => r.Minutes == e.ReminderMinutes);
        showAs.SelectedIndex = (int)e.ShowAs; hidden.IsChecked = e.Private;
    }
    /// <summary>What an attendee can read but not change.</summary>
    void Facts()
    {
        void Put(FrameworkElement value, string label, double top = Space.X3) { var line = new DockPanel { Margin = new(0, top, 0, 0) }; var name = LabelText(label, "Sub", Type.Secondary); name.Width = LabelColumn; name.VerticalAlignment = VerticalAlignment.Top; name.Margin = new(0, 1, 0, 0); line.DockIn(name); line.DockIn(value); form.Children.Add(line); }
        TextBlock Say(string text, string color = "Ink", double size = Type.Body) { var t = Wrapped("", color, size); t.Bidi(text); return t; }
        TextBlock Timely(TextBlock t, Func<string> text) => t.Timed(() => t.Bidi(text()), true);
        var e = before; var heading = Say(CalendarBook.TitleOf(e), "Ink", Type.Subject); heading.FontWeight = FontWeights.SemiBold; heading.Margin = new(0, Space.X2, 0, Space.X1); if (e.Cancelled) heading.TextDecorations = TextDecorations.Strikethrough; form.Children.Add(heading);
        var when = new StackPanel(); when.Children.Add(Timely(Say(""), () => book.When(book.Place(e)))); if (!e.AllDay && !CalendarTime.SameTime(zone, book.Zone, e.Start)) when.Children.Add(Timely(Say("", "Sub", Type.Secondary), () => $"{CalendarTime.Range(CalendarTime.In(e.Start, zone).DateTime, CalendarTime.In(e.End, zone).DateTime, false, book.Today)} in {CalendarTime.City(zone)}")); Put(when, "When");
        if (e.RecurrenceRule != null) Put(Say(scope == SeriesScope.ThisOccurrence ? "One occurrence of a series" : repeat.Describe()), "Repeat");
        if (e.Location.Length > 0) Put(Say(e.Location), "Location"); Put(Say(e.Organizer.ToString()), "Organiser");
        var people = new WrapPanel();
        foreach (var a in e.Attendees)
        {
            var name = LabelText("", "Ink", Type.Body); name.Bidi(a.Address.Display); var line = Line(name); line.Margin = new(0, 0, Space.X4, Space.X1); line.ToolTip = a.Address + (CalendarBook.Done(a.Status) is { Length: > 0 } s ? "\n" + s : "") + (a.Optional ? "\nOptional" : ""); line.Named($"{a.Address.Display}, {CalendarBook.Done(a.Status)}");
            if (a.Status is ResponseStatus.Accepted or ResponseStatus.Tentative or ResponseStatus.Declined) { var m = MeetingBar.Mark(a.Status, Type.Caption); m.Margin = new(Space.X1 + 2, 0, 0, 0); line.Children.Add(m); }
            people.Children.Add(line);
        }
        if (e.Attendees.Count > 0) Put(people, "People");
        if (e.HideAttendees) Put(Say("The organiser hid the attendee list.", "Sub", Type.Secondary), e.Attendees.Count > 0 ? "" : "People", 0);
        if (e.OnlineMeetingUrl != null) Put(Say(e.OnlineMeetingUrl, "Sub", Type.Secondary), "Online");
    }
    (string Back, string Text) sheet;
    async Task LoadBodyAsync() => await Desk.Guard(async () =>
    {
        sheet = Sheet;
        if (editor != null)
        {
            var (back, text) = Sheet; var clean = Desk.Work.Formats.Sanitise(html); bool rtl = clean.Length > 0 ? clean[..Math.Min(400, clean.Length)].Contains("dir=\"rtl\"", StringComparison.OrdinalIgnoreCase) : false;
            await editor.LoadAsync(new EditorDocument(clean, rtl, WritingFonts.With(Pref.Font), Pref.FontSize, back, text), (cid, _) => Task.FromResult<(byte[], string)?>(pictures.TryGetValue(cid, out var p) ? p : null));
        }
        else if (reader != null)
        {
            bool dark = Pref.DarkMessages && Palette.IsDark; var content = new MessageContent { Key = new(before.Account, "event:" + before.Uid), Html = Paragraph().Replace(before.BodyHtml, "$0 dir=\"auto\"") };
            var shown = await Task.Run(() => Desk.Work.Formats.Render(content, new RenderOptions { DarkSurface = dark, Background = Sheet.Back, Foreground = Sheet.Text }));
            await reader.ShowAsync(shown, (_, _) => Task.FromResult<(byte[], string)?>(null), CancellationToken.None);
        }
        Ready = true;
    }, "The description could not be shown.");
    (string Back, string Text) Sheet => Pref.DarkMessages && Palette.IsDark ? (Palette.Hex("Paper"), Palette.Hex("Ink")) : ("#FFFFFF", "#1B1B1B");
    protected override void Restyle()
    {
        if (paper == null) return;
        paper.Margin = Pref.Rounded ? new(Space.X2, 0, Space.X2, Space.X2) : new(0); paper.CornerRadius = new(Pref.Rounded ? Metric.PanelRadius : 0); paper.BorderThickness = new(Pref.PanelOutlines ? 1 : 0); paper.SetResourceReference(Border.BorderBrushProperty, "Line");
        var margin = Pref.Rounded ? new Thickness(Space.X4, Space.X2, Space.X4, Space.X3) : new Thickness(0); var color = ColorOf(Sheet.Back).Color;
        if (editor != null) { editor.Margin = margin; editor.Zoom = Pref.ReaderZoom * TextScale; editor.Surround = color; }
        if (reader != null) { reader.Margin = margin; reader.Zoom = Pref.ReaderZoom * TextScale; reader.Surround = color; }
        // The description follows a theme that changes while the window is open. The colours are for the screen only.
        if (Ready && !gone && sheet != Sheet) { if (editor != null) { sheet = Sheet; _ = Desk.Guard(() => editor.PaperAsync(sheet.Back, sheet.Text), "Could not change the colours of the page."); } else _ = LoadBodyAsync(); }
        Fit();
    }
    /// <summary>The browser under the form can't be scrolled with it, so the form gives way when the window is low.</summary>
    void Fit()
    {
        // What the form and the description share. The margins of what stands above them are not theirs.
        strip.Most = page.ActualHeight - crown.ActualHeight - crown.Margin.Top - crown.Margin.Bottom - bars.ActualHeight - 90 - LeastDescription - 2 * Space.X4;
        double room = page.ActualHeight - crown.ActualHeight - crown.Margin.Top - crown.Margin.Bottom - bars.ActualHeight; if (stripRow is { IsVisible: true }) room -= stripRow.ActualHeight + stripRow.Margin.Bottom; if (room <= 0) return;
        // The description keeps two lines of its own, with its margins and the rule above it, for as long as the form still has its least height.
        var around = (editor ?? (FrameworkElement?)reader)?.Margin ?? default; double least = LeastDescription + around.Top + around.Bottom + Space.X1;
        double most = Math.Max(90, room - Math.Max(least, Math.Min(170, room * .38)));
        // A form that has to scroll ends with a whole row, or with a whole line of a row whose fields wrap: the rule under it never runs through a field at rest.
        // Where that would give away much of a low window, a tall row such as everybody's times is cut instead, and shows that more follows.
        if (form.IsLoaded && form.ActualHeight + form.Margin.Top + form.Margin.Bottom > most + .5)
        {
            var ends = new List<double>();
            foreach (var row in form.Children.OfType<FrameworkElement>().Where(r => r.IsVisible))
            {
                if (row is Panel line) foreach (var wrap in line.Children.OfType<WrapPanel>().Where(p => p.IsVisible))
                    ends.AddRange(wrap.Children.OfType<FrameworkElement>().Where(c => c.IsVisible).Select(c => wrap.TranslatePoint(new(0, LayoutInformation.GetLayoutSlot(c).Bottom), form).Y + form.Margin.Top));
                ends.Add(row.TranslatePoint(new(0, row.ActualHeight), form).Y + form.Margin.Top + Space.X1);
            }
            if (ends.Where(end => end <= most).DefaultIfEmpty(0).Max() is > 0 and var whole && most - whole < 90) most = whole;
        }
        scroll.MaxHeight = most;
    }
    internal ScrollViewer FormView => scroll; internal StackPanel Form => form;
    void Reflect()
    {
        bool all = allDay.IsChecked == true, people = Invited; start.Show(!all); end.Show(!all); zoneButton.Show(!all); bool manyDays = until.SelectedDate != from.SelectedDate; until.Show(all || manyDays);
        optionalRow.Show(showOptionalRow || optional.People.Count > 0 || optional.Unresolved.Length > 0); showOptional.Show(optionalRow.Visibility != Visibility.Visible);
        roomsRow.Show(showRoomsRow || rooms.People.Count > 0 || rooms.Unresolved.Length > 0); showRooms.Show(roomsRow.Visibility != Visibility.Visible); ShowNotes(); ShowTags(); availabilityRow.Show(people && !all);
        zoneText.Text = CalendarTime.Label(zone, Start); zoneButton.Named("Time zone, " + zoneText.Text); repeatText.Text = scope == SeriesScope.ThisOccurrence ? "One occurrence of a series" : repeat.Describe(); repeatButton.Named("Repeat, " + repeatText.Text);
        otherZone.Text = !all && !CalendarTime.SameTime(zone, book.Zone, Start) ? $"{CalendarTime.Range(CalendarTime.In(Start, book.Zone).DateTime, CalendarTime.In(End, book.Zone).DateTime, false, book.Today)} in {CalendarTime.City(book.Zone)}, your time zone" : ""; otherZone.Show(otherZone.Text.Length > 0);
        bool practice = book.Work.Provider.Info is { Live: false }, asked = link == ICalendar.AskForMeeting; string? maker = book.Of(before.Account)?.Meetings; bool can = practice || maker != null;
        // Whether people will be able to join from afar shows at the top in plain words, before anything is sent.
        // A meeting the service has made stays one. Only a wish can be taken back.
        bool on = link != null, free = practice || asked || maker == null; removeLink.Show(free); linkRow.Show(on);
        onlineText.Text = on ? "Online meeting added" : "Add online meeting"; onlineIcon.Text = on ? "\uE73E" : Icons.Video; foreach (var part in new[] { onlineIcon, onlineText }) part.SetResourceReference(TextBlock.ForegroundProperty, on || part == onlineIcon ? "Accent" : "Ink"); linkButton.Named(onlineText.Text).Tint(on ? "Pick" : "Field");
        linkButton.IsEnabled = on ? free : can; linkButton.ToolTip = on ? free ? "Click to take it out again" : "A meeting that has been made can't be turned back into an ordinary one." : can ? null : NoMeetings; ToolTipService.SetShowOnDisabled(linkButton, true);
        linkText.Text = asked ? $"{maker} adds its link when you save" : link + (link != null && practice ? "  (practice link)" : ""); linkText.ToolTip = asked ? null : practice ? "A practice link on a reserved domain. It opens no real meeting." : link;
        calendarText.Text = book.Work.AccountOf(before.Account)?.Name ?? before.Account;
        sendText.Text = Sends ? fresh ? "Send" : "Send update" : "Save"; send.Named(sendText.Text); sendIcon.Text = Sends ? Icons.Sent : Icons.Save; if (book.Obstacle == null) send.ToolTip = !Sends ? "Ctrl+S" : Pref.CtrlEnterSends == true ? "Ctrl+Enter" : null;
        if (!mine) send.Show(dirty);
        string name = mine ? title.Text.Trim() : CalendarBook.TitleOf(before); caption.Text = Title = name.Length > 0 ? name : fresh ? people ? "New meeting" : "New event" : "(No title)";
        state.Text = !mine ? before.Cancelled ? "This meeting was cancelled" : "" : drafted && !dirty ? fresh ? "Draft saved" : "Kept on this PC, not sent" : drafted && fresh ? "Draft" : ""; state.Show(state.Text.Length > 0);
    }
    /// <summary>Whether the button sends something to others. Where it does, nothing but the button and its own shortcut may.</summary>
    bool Sends => mine && (Invited || before.Attendees.Count > 0);
    bool Invited => required.People.Count + optional.People.Count + rooms.People.Count > 0 || required.Unresolved.Length + optional.Unresolved.Length + rooms.Unresolved.Length > 0;
    DateTimeOffset Start => CalendarTime.At((from.SelectedDate ?? DateTime.Today).Date + (allDay.IsChecked == true ? default : start.Value), zone);
    DateTimeOffset End => allDay.IsChecked == true ? CalendarTime.At((until.SelectedDate ?? from.SelectedDate ?? DateTime.Today).Date.AddDays(1), zone) : CalendarTime.At((until.SelectedDate ?? from.SelectedDate ?? DateTime.Today).Date + end.Value, zone);
    void Ask()
    {
        if (!mine || !Invited || allDay.IsChecked == true || filling || End <= Start) return;
        var statuses = before.Attendees.GroupBy(a => a.Address.Address, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Status, StringComparer.OrdinalIgnoreCase);
        DateTime a = CalendarTime.In(Start, book.Zone).DateTime, b = CalendarTime.In(End, book.Zone).DateTime; var self = fresh ? null : book.Place(before); bool running = scope == SeriesScope.WholeSeries && repeat.Kind != RepeatKind.None && a < book.Today; ahead = default;
        if (running && repeat.Next(a.Date, book.Today) is { } soon)
        {
            // A series that began long ago is judged by its next occurrence.
            var by = ahead = soon - a.Date; a += by; b += by; if (self != null) self = self with { Start = soon + self.Start.TimeOfDay, End = soon + self.Start.TimeOfDay + (self.End - self.Start) };
        }
        availability.Show(before.Account, [.. required.People, .. optional.People, .. rooms.People], a, b, self, statuses, !running);
    }

    // ---- Changing ----------------------------------------------------------------------------------------------------

    void Touch() { if (filling || gone) return; dirty = true; Reflect(); keep.Stop(); keep.Start(); }
    void Set(DateTime a, DateTime b)
    {
        filling = true; from.SelectedDate = a.Date; start.Value = a.TimeOfDay; until.SelectedDate = b.Date; end.Value = b.TimeOfDay; length = b - a; filling = false; Follow(); Reflect(); Ask(); ShowResponses();
    }
    /// <summary>Takes the time from an event that was dragged in the calendar. It is a change like one that was typed.</summary>
    internal void MoveTo(CalendarEvent moved)
    {
        var (a, b) = CalendarTime.Wall(moved, zone); bool all = allDay.IsChecked == true; Set(a, all ? b.AddDays(-1) : b); if (all) length = b - a; Touch();
    }
    /// <summary>Moving the start takes the end along. Moving the end changes the length.</summary>
    void Moved(object source)
    {
        if (filling || from.SelectedDate is not { } day) return;
        bool all = allDay.IsChecked == true; filling = true; var a = day.Date + (all ? default : start.Value);
        if (source == from || source == start) { var b = a + length; until.SelectedDate = all ? b.Date.AddDays(-1) : b.Date; if (!all) end.Value = b.TimeOfDay; }
        else
        {
            var b = (until.SelectedDate ?? day).Date + (all ? TimeSpan.FromDays(1) : end.Value);
            // An end typed before the start on the same day means the next day, as with a late event. The same time as the start doesn't mean a whole day.
            if (!all && b < a && source == end && until.SelectedDate == from.SelectedDate) { b = b.AddDays(1); until.SelectedDate = b.Date; } else if (!all && source == end && b - a >= TimeSpan.FromDays(1) && length < TimeSpan.FromDays(1)) { b = b.AddDays(-1); until.SelectedDate = b.Date; }
            if (b > a) length = b - a;
        }
        filling = false; if (source == from) Follow(day); Reflect(); Touch(); Ask();
    }
    DateTime lastDay;
    /// <summary>Keeps the pattern and the first date in agreement: a new date moves a simple pattern, a new pattern moves the date.</summary>
    void Follow(DateTime? day = null)
    {
        if (day is { } d && repeat.Foreign == null)
        {
            if (repeat.Kind == RepeatKind.Weekly && repeat.Days.Count == 1) repeat = repeat with { Days = [d.DayOfWeek] };
            else if (repeat.Kind is RepeatKind.Monthly or RepeatKind.Yearly && repeat.Ordinal == 0) repeat = repeat with { MonthDay = d.Day, Month = repeat.Kind == RepeatKind.Yearly ? d.Month : 0 };
            else if (repeat.Kind is RepeatKind.Monthly or RepeatKind.Yearly) repeat = repeat with { Ordinal = (d.Day - 1) / 7 + 1 is var n and <= 4 ? n : -1, Days = [d.DayOfWeek], Month = repeat.Kind == RepeatKind.Yearly ? d.Month : 0 };
        }
        if (from.SelectedDate is { } first && repeat.Moved(first) is { } better && better != lastDay)
        {
            lastDay = better; var by = better - first.Date; filling = true; from.SelectedDate = better; until.SelectedDate = until.SelectedDate + by; filling = false; lastDay = default;
        }
    }
    void AskRepeat() { if (RepeatDialog.Ask(this, repeat, (from.SelectedDate ?? DateTime.Today).Date, book.Week) is { } next && !next.Same(repeat)) { Pattern = next; Ask(); } }
    void ZoneMenu()
    {
        var items = ZoneDialog.Common(zone, book.Zone).Select(z => (Control)Option(CalendarTime.Label(z, Start), () => { Zone = z; Ask(); }, check: CalendarTime.Iana(z) == CalendarTime.Iana(zone))).ToList();
        items.Add(new Separator()); items.Add(Option("More time zones…", () => { if (ZoneDialog.Ask(this, Start) is { } z) { Zone = z; Ask(); } })); Pop(zoneButton, items);
    }
    internal const string NoMeetings = "Correspo can't create online meetings in this mailbox.";
    /// <summary>The button at the top: puts an online meeting in, or takes the wish for one out again.</summary>
    void Online() { if (link == null) AddLink(); else { link = null; Reflect(); Touch(); } }
    internal void AddLink()
    {
        if (link != null || !mine) return;
        if (book.Of(before.Account)?.Meetings != null) { link = ICalendar.AskForMeeting; Reflect(); Touch(); return; }
        var domain = book.Work.AccountOf(before.Account)?.Address.Domain; if (string.IsNullOrEmpty(domain)) return;
        link = $"https://meet.{domain}/join/{Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant()}"; Reflect(); Touch();
    }

    // ---- Saving ------------------------------------------------------------------------------------------------------

    CalendarEvent Current()
    {
        int? minutes = reminder.SelectedIndex >= 0 && reminder.SelectedIndex < reminders.Length ? reminders[reminder.SelectedIndex].Minutes : before.ReminderMinutes;
        var own = before with { ReminderMinutes = minutes, ShowAs = (BusyStatus)Math.Max(0, showAs.SelectedIndex), Private = hidden.IsChecked == true, Categories = categories };
        if (!mine) return own;
        Attendee As(MailAddress a, bool maybe) => before.Attendees.FirstOrDefault(x => x.Address.Same(a.Address)) is { } known ? known with { Optional = maybe } : new Attendee(a, maybe, ResponseStatus.NotResponded);
        bool all = allDay.IsChecked == true; DateTimeOffset a = Start, b = End; string iana = CalendarTime.Iana(zone);
        // A rule that only reads differently would count as a new pattern and drop every changed occurrence.
        var old = CalendarTime.Zone(before.TimeZone) is { } was ? Repeat.Read(before.RecurrenceRule, CalendarTime.In(before.Start, was).DateTime, was) : Repeat.Never;
        string? rule = scope == SeriesScope.ThisOccurrence || old.Same(repeat) && before.AllDay == all && (repeat.Until == null || a.TimeOfDay == before.Start.TimeOfDay) ? before.RecurrenceRule : repeat.Rule(zone, all);
        return own with
        {
            Title = title.Text.Trim(), Location = place.Text.Trim(), BodyHtml = html, AllDay = all, Start = all && before.AllDay && a.Date == before.Start.Date ? before.Start : a, End = all && before.AllDay && b.Date == before.End.Date ? before.End : b,
            TimeZone = CalendarTime.Zone(before.TimeZone) is { } z && CalendarTime.Iana(z) == iana ? before.TimeZone : iana, RecurrenceRule = rule, OnlineMeetingUrl = link,
            Attendees = [.. required.People.Select(p => As(p, false)), .. optional.People.Where(p => !required.People.Any(r => r.Same(p.Address))).Select(p => As(p, true)), .. rooms.People.Where(p => !required.People.Concat(optional.People).Any(r => r.Same(p.Address))).Select(p => As(p, false) with { Resource = true })],
            HideAttendees = hide, RequestResponses = asks, AllowProposals = offers, Files = !filesTouched ? null : [.. files.Select(f => f.File)], HasFiles = filesTouched ? files.Count > 0 : before.HasFiles
        };
    }

    async Task ReadBodyAsync()
    {
        if (editor == null || !Ready) return;
        await editor.CatchUpAsync(); if (!bodyTouched) return;
        // The words on the page may be older than the ones that were typed. So they are looked at before they go anywhere.
        if (!editor.Ready) throw new MailException(MailError.Invalid, await editor.BackAsync() ? MailEditorView.Torn : MailEditorView.Stuck);
        var text = await editor.HtmlAsync();
        // The calendar has no place for separate picture files, so pictures travel inside the description.
        html = Cid().Replace(text, m => pictures.TryGetValue(Uri.UnescapeDataString(m.Groups[1].Value), out var p) ? $"data:{p.Type};base64,{Convert.ToBase64String(p.Bytes)}" : m.Value);
        if (html.Length < 400 && !html.Contains("<img", StringComparison.OrdinalIgnoreCase) && Desk.Work.Formats.PlainText(html).Trim().Length == 0) html = "";
    }
    /// <summary>Paragraphs that don't say which way they run. Calendars often lose that for Arabic.</summary>
    [GeneratedRegex(@"<(?:p|div|li|td|h[1-6])\b(?![^>]*\bdir\s*=)", RegexOptions.IgnoreCase)] private static partial Regex Paragraph();
    [GeneratedRegex(@"cid:([^""'\s)>]+)", RegexOptions.IgnoreCase)] private static partial Regex Cid();
    async Task KeepAsync()
    {
        if (!dirty || closing || gone) return;
        try { await ReadBodyAsync(); if (dirty && !closing && !gone) Snapshot().Write(book.Work, id); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Desk.Record(ex); }
    }
    void Block(string why) { bars.Children.Clear(); bars.Children.Add(ReaderView.Bar(Icons.Warning, why, true)); }

    /// <summary>Saves or sends. True when the calendar has it. Otherwise the window stays open and says why.</summary>
    internal async Task<bool> SaveAsync()
    {
        if (busy) return false;
        var task = SendAsync(); working = task; return await task;
    }
    async Task<bool> SendAsync()
    {
        busy = true; send.IsEnabled = false; bars.Children.Clear(); long asked = Environment.TickCount64; bool told = false; answers.Clear();
        try
        {
            if (book.Obstacle is { } no) { Block(no); return false; }
            if (book.Provider is not { } calendar) return false;
            if (mine)
            {
                if (allDay.IsChecked != true && (!start.Take() || !end.Take())) { Block($"Enter times such as {DayClock.Example}."); return false; }
                if (from.SelectedDate == null || until.SelectedDate == null) { Block("Choose a date."); return false; }
                if (End < Start || allDay.IsChecked == true && until.SelectedDate < from.SelectedDate) { Block("The end has to be after the start."); return false; }
                await ArrivedAsync(); await required.ResolveAsync(); await optional.ResolveAsync(); await rooms.ResolveAsync();
                if (Unclear()) return false;
                if (new[] { required, optional, rooms }.SelectMany(b => b.Unseen(asked)).ToList() is { Count: > 0 } guessed) { Block(string.Join(" ", guessed)); return false; }
                await ReadBodyAsync();
            }
            // Asked again after a lost answer, the calendar recognises the event and invites nobody twice.
            CalendarEvent Fields() => Current() is var now && fresh ? now with { Uid = $"{id:N}@{(book.Work.AccountOf(now.Account)?.Address.Domain is { Length: > 0 } home ? home : "correspo.invalid")}" } : now;
            var (next, opened) = (Fields(), before); int looks = 0;
            for (bool sure = false; ; sure = true)
            {
                var news = !mine ? EventNews.Nobody : !fresh ? EventChanges.News(opened, next) : next.Attendees.Count > 0 ? EventNews.Everyone : EventNews.Nobody;
                var some = await AskedAsync(calendar, opened, next, news, sure); if (some == null) return false;
                // The calendar may have been asked something meanwhile, and the fields stayed open. What was entered then goes along.
                if (mine && looks++ < 3) { await ReadBodyAsync(); if (Unclear()) return false; var now = Fields(); if (EventChanges.Between(next, now) != EventPart.None) { next = now; continue; } }
                // Shown in the calendar at once, and this window steps aside. It comes back with the reason if the service says no.
                told = news != EventNews.Nobody; await KeepAsync(); var going = book.Begin(Going(next, opened)); Leave(); bool done = false; EventClash? clash = null;
                try { await calendar.SaveEventAsync(next, scope, told, book.Work.Life, some == true, fresh ? null : opened); done = true; } catch (EventClash ex) { clash = ex; } finally { book.End(going, done); }
                if (clash != null)
                {
                    told = false; if (!Return("Not saved. It was changed somewhere else while it was open here.") || leaving) return false;
                    var choice = ClashDialog.Ask(this, book, clash, "Keep editing"); if (choice == ClashDialog.Choice.Back) return false;
                    looks = 3; (next, opened) = (choice == ClashDialog.Choice.Mine ? clash.Mine : clash.Theirs, clash.Now); bars.Children.Clear(); if (EventChanges.Between(opened, next) != EventPart.None) continue;
                }
                closing = true; dirty = false; book.DropDraft(id); UnsavedEvent.Forget(book.Work, id); if (told) book.Work.Mailbox.RememberRecipients(next.Attendees.Select(a => a.Address));
                Desk.Say(clash != null ? "Nothing was sent. The meeting stays as it was changed elsewhere." : told ? fresh ? "Invitation sent" : next.Attendees.Count == 0 ? "Saved. The people you removed were told." : some == true ? "Update sent to the people who changed" : "Update sent to everyone" : "Saved in your calendar");
                break;
            }
            if (!gone && !leaving) Close();
            return true;
        }
        catch (OperationCanceledException) { Return("Not saved. It was stopped."); return false; }
        catch (Exception ex) { if (ex is not MailException) Desk.Record(ex); Return(ex is MailException { Begun: true } ? ex.Message : told && ex is not MailException { Error: MailError.Rejected or MailError.Invalid or MailError.AccessDenied or MailError.ReadOnly or MailError.NotSupported or MailError.TooLarge }
            ? $"It isn't certain that this was sent. {Desk.Explain(ex)} Sending it again is safe: nobody is told twice." : "Not saved. " + Desk.Explain(ex)); return false; }
        finally { busy = false; if (!gone) send.IsEnabled = book.Obstacle == null; }
    }
    /// <summary>Whether somebody typed a name that belongs to nobody yet. Says so.</summary>
    bool Unclear()
    {
        if ((required.Unresolved + optional.Unresolved + rooms.Unresolved).Trim() is not { Length: > 0 } unclear) return false;
        Block($"“{unclear}” is not a person or address yet. Choose someone or enter a full address."); return true;
    }
    /// <summary>What was answered while this goes out. When something was entered meanwhile everything is looked at again, and nobody wants to hear the same question twice.</summary>
    readonly Dictionary<string, int> answers = [];
    int Once(string title, string why, params string[] buttons) => answers.TryGetValue(title + why, out int known) ? known : answers[title + why] = Dialog.Ask(this, title, why, buttons);
    /// <summary>What has to be asked before this goes out. Null when the person backs out, and otherwise whether only those who came or went hear of it.</summary>
    /// <param name="sure">Whether they have already said that they want to send it as it is.</param>
    async Task<bool?> AskedAsync(ICalendar calendar, CalendarEvent opened, CalendarEvent next, EventNews news, bool sure)
    {
        var changed = fresh ? EventPart.None : EventChanges.Between(opened, next);
        if (mine && opened.RecurrenceRule != null && scope == SeriesScope.WholeSeries && (changed & EventPart.Time) != 0 && await ApartAsync(calendar, opened) is { } apart && Once("Change the whole series?", apart, "Change the series", "Keep editing") != 0) return null;
        if (news == EventNews.Nobody) return false;
        if (!sure)
        {
            var doubts = new List<string>(); if (next.Title.Length == 0) doubts.Add("It has no title."); if (next.End <= book.Work.Clock.GetUtcNow() && next.RecurrenceRule == null) doubts.Add("Its time has already passed.");
            if (doubts.Count > 0 && Once("Send this meeting?", string.Join(" ", doubts), "Send", "Keep editing") != 0) return null;
        }
        if (fresh || (changed & ~EventChanges.Own) != EventPart.People) return false;
        var (added, left, other) = EventChanges.Moves(opened, next); string own = (changed & EventChanges.Own) != 0 ? " Your own settings are saved too, and nobody hears of those." : "";
        // Somebody who no longer has to come, or now does, is a change to the meeting itself.
        if (other > 0) return opened.Attendees.Count + added < 2 || Once("Everyone gets the update", $"You changed who has to come. Everyone in the meeting hears of that.{own}", "Send to everyone", "Keep editing") == 0 ? false : null;
        // Microsoft tells everyone of any other change. Only when nothing but the list of people is new can the others be left in peace, and then it is the organiser's choice.
        if (news != EventNews.OnlyThoseChanged || next.Attendees.Count <= added) return false;
        string who = left == 0 ? "added" : added == 0 ? "removed" : "added or removed", one = added + left == 1 ? "person" : "people";
        return Once("Who gets the update?", $"You {(left == 0 ? "added" : added == 0 ? "removed" : "changed")} {(left == 0 || added == 0 ? Plural(added + left, "person", "people") : "the list of people")}. Nothing else in the meeting is different.{own}{(added > 0 && next.HasFiles ? " The files in it only go along when everyone gets the update." : "")}", $"Only the {one} {who}", "Everyone", "Keep editing") switch { 0 => true, 1 => false, _ => null };
    }
    /// <summary>What a new time or pattern does to the dates of a series that were changed or cancelled. Null when there are none.</summary>
    async Task<string?> ApartAsync(ICalendar calendar, CalendarEvent series)
    {
        const string back = "A new time or pattern puts every date back in line with the series.";
        try
        {
            var apart = await calendar.ApartAsync(series, book.Work.Life); if (apart.Changed + apart.Cancelled == 0) return null;
            string changed = Plural(apart.Changed, "date was changed", "dates were changed") + " separately", cancelled = apart.Cancelled == 1 ? "1 was cancelled" : $"{apart.Cancelled:N0} were cancelled";
            return $"{(apart.Cancelled == 0 ? changed : apart.Changed == 0 ? Plural(apart.Cancelled, "date was cancelled", "dates were cancelled") : changed + " and " + cancelled)}. {back}{(apart.Cancelled > 0 ? " A cancelled date can come back, so look at the calendar afterwards." : "")}";
        }
        // Not knowing is no reason to keep silent, and none to stand in the way either.
        catch (MailException ex) when (ex.Error != MailError.Offline) { return $"Correspo couldn't find out whether single dates were changed or cancelled. {back} A cancelled date can come back, so look at the calendar afterwards."; }
    }
    async Task AnswerAsync(ResponseStatus r, ReplyMode mode)
    {
        var task = book.RespondAsync(this, before, r, mode, scope); working = task; if (await task is not { } answered) return;
        // The answer decides how the time is shown, but a reminder or privacy change made here still has to be saved.
        bool changed = dirty; var kept = Current(); before = answered; filling = true; showAs.SelectedIndex = (int)answered.ShowAs; filling = false;
        dirty = changed && (kept.ReminderMinutes != answered.ReminderMinutes || kept.Private != answered.Private); if (dirty) await SaveAsync(); else Finish();
    }
    async Task ProposeAsync() { var task = book.ProposeAsync(this, before); working = task; if (await task != null) Finish(); }
    async Task DeleteAsync() { var task = book.DeleteAsync(this, before, scope); working = task; if (await task) Finish(); }
    async Task ForwardAsync()
    {
        if (!await book.ForwardAsync(this, before, scope) || !mine || gone) return;
        // Those invited now are on the list, and saving this window must not take them off again.
        await Desk.Guard(async () =>
        {
            if (await book.Provider!.EventByUidAsync(before.Account, before.Uid, before.Occurrence, book.Work.Life) is not { } now || gone) return;
            var added = now.Attendees.Where(a => !before.Attendees.Any(b => b.Address.Same(a.Address.Address))).ToList(); before = before with { Attendees = [.. before.Attendees, .. added] };
            bool changed = dirty; filling = true; required.Add(added.Select(a => a.Address)); filling = false; dirty = changed; ShowResponses(); Reflect(); Ask();
        }, "The new people could not be shown here. Open the event again before you change it.");
    }
    void Finish() { closing = true; dirty = false; UnsavedEvent.Forget(book.Work, id); if (!gone) Close(); }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closing) return;
        if (away)
        {
            // Out of sight, and the service is still answering. What it says decides, but not for longer than a person waits. What was written is on disk either way.
            leaving = true; try { Wait(Task.WhenAny(working, Task.Delay(TimeSpan.FromSeconds(10)))); } finally { leaving = false; }
            if (closing || !working.IsCompleted) return;
            if (!away) { e.Cancel = true; Dispatcher.InvokeAsync(Appear); return; }
            if (!dirty) { UnsavedEvent.Forget(book.Work, id); return; }
        }
        if (busy) { e.Cancel = true; return; }
        // Whoever closes the window right after the last word is asked about it as well. A page that doesn't answer holds nobody up.
        if (!dirty && editor != null && Ready) { Wait(Task.WhenAny(editor.CatchUpAsync(), Task.Delay(TimeSpan.FromSeconds(1)))); if (closing || gone) return; if (busy) { e.Cancel = true; return; } }
        if (!dirty) { UnsavedEvent.Forget(book.Work, id); if (drafted && !fresh) Desk.Say($"Your changes to “{caption.Text}” are kept on this PC and not sent.", "Open", () => book.OpenDraft(Owner as FrameWindow ?? book.Main ?? Desk.Windows.First(), id)); return; }
        if (fresh && !drafted && !Entered) { closing = true; dirty = false; UnsavedEvent.Forget(book.Work, id); return; }
        // Closing can't wait for a task, and whoever closes the window may close the mailbox next. So this answers before it returns.
        Wait(KeepAsync());
        if (fresh && (drafted || Invited))
        {
            int kept = Dialog.Warn(this, drafted ? "Save the draft?" : "Save this as a draft?", $"“{caption.Text}” {(Invited ? "hasn't been sent to anyone" : "isn't in your calendar")} yet.", "Save draft", "Discard", "Keep editing");
            if (kept == 0) { e.Cancel = !Wait(SaveDraftAsync()); closing = !e.Cancel; } else if (kept == 1) { closing = true; dirty = false; UnsavedEvent.Forget(book.Work, id); } else e.Cancel = true;
            return;
        }
        int choice = Dialog.Ask(this, sendText.Text == "Save" ? "Save your changes?" : fresh ? "Send this meeting?" : "Send your changes?", $"“{caption.Text}” has changes that are not in the calendar yet.", sendText.Text, "Don't save", "Keep editing");
        if (choice == 0) { leaving = true; try { e.Cancel = !Wait(SaveAsync()); } finally { leaving = false; } }
        else if (choice == 1) { closing = true; dirty = false; UnsavedEvent.Forget(book.Work, id); }
        else e.Cancel = true;
    }
    static T Wait<T>(Task<T> task) { Wait((Task)task); return task.GetAwaiter().GetResult(); }
    static void Wait(Task task)
    {
        if (task.IsCompleted) return;
        var frame = new DispatcherFrame(); _ = task.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext()); Dispatcher.PushFrame(frame);
    }

    // ---- Keys --------------------------------------------------------------------------------------------------------

    internal bool Press(Key key, ModifierKeys mods)
    {
        switch (key, mods)
        {
            // Saving keeps what was written and tells nobody. Where the button would send it, it is kept on this PC instead of in the calendar.
            case (Key.S, ModifierKeys.Control) when Sends: Dispatcher.InvokeAsync(SaveDraftAsync); return true;
            case (Key.S, ModifierKeys.Control): case (Key.Enter, ModifierKeys.Control) when Pref.CtrlEnterSends == true: if (mine || dirty) Dispatcher.InvokeAsync(SaveAsync); return true;
            case (Key.V, ModifierKeys.Control) when mine && Clipped() is { Length: > 0 } paths: _ = AttachAsync(paths); return true;
            case (Key.Escape, 0) when !from.IsDropDownOpen && !until.IsDropDownOpen && !reminder.IsDropDownOpen && !showAs.IsDropDownOpen && Mouse.Captured == null: Dispatcher.InvokeAsync(Close); return true;
            default: return false;
        }
    }
}
