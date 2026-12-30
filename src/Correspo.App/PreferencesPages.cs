using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using Correspo.Live;

namespace Correspo.Shell;

sealed partial class PreferencesWindow
{
#if CHECKS
    internal static string? NoticesFolder;
#endif
    PreferenceSample? sample; WaitView? waitSample;

    static readonly double[] sizes = [8, 9, 10, 10.5, 11, 12, 14, 16, 18, 20, 24];

    // ---- Appearance --------------------------------------------------------------------------------------------------

    PreferenceForm BuildAppearance()
    {
        var form = new PreferenceForm(); var grids = new List<UniformGrid>();
        sample = new PreferenceSample(Desk.Work?.Now ?? DateTimeOffset.Now, () => draft.ScrollSpeed, () => draft.Animations && SystemParameters.ClientAreaAnimation, () => draft.SmoothScrolling && draft.Animations && SystemParameters.ClientAreaAnimation);
        form.Section("Theme", true, "dark light mode night day background base colour color black white match windows system");
        Colours("Base", "Theme", "System", [("Light", Palette.Bases.Take(10)), ("Dark", Palette.Bases.Skip(10))], () => draft.Theme, v => draft.Theme = v, () => draft.CustomMain, v => draft.CustomMain = v);
        form.Section("Accent", words: "colour color highlight tint custom buttons selection");
        Colours("Accent", "Accent", null, [("", Palette.Choices)], () => draft.Palette, v => draft.Palette = v, () => draft.Custom, v => draft.Custom = v);

        form.Section("Window", words: "layout shape spacing");
        form.Setting("Corners", Pair("Corners", "Rounded", "Straight", draft.Rounded, v => { draft.Rounded = v; Preview(); }), words: "rounded straight square radius shape");
        form.Setting("Spacing", Pair("Spacing", "Roomy", "Compact", !draft.Compact, v => { draft.Compact = !v; Preview(); }),
            "Compact makes rows, bars and buttons lower everywhere in Correspo and leaves the preview line out of the message list, so more fits on the screen.", "density comfortable tight breathable size rows height message list");
        form.Toggle("Outlines around panels", draft.PanelOutlines, v => { draft.PanelOutlines = v; Preview(); }, words: "borders lines frames edges").Id("Appearance.Outlines");
        form.Toggle("Put away subjects without mail for 6 months", draft.GatherQuiet, v => draft.GatherQuiet = v, "They stand together in one row at the end of the subject list, which opens with a click. A subject comes back up as soon as it gets mail, and one with a draft stays where it is.", "old older inactive quiet hide subjects half a year archive").Id("Appearance.Quiet");
        form.Toggle("Show Back and Forward buttons", draft.ShowBackForward, v => draft.ShowBackForward = v,
            "Two arrows at the top of the main window that go back to where you were. Alt+Left, Alt+Right and the back and forward buttons of a mouse work either way.", "navigation history previous next arrows toolbar").Id("Appearance.BackForward");

        form.Choices("The open email in the list", draft.Open, v => { draft.Open = v; Preview(); },
            ("Outlined", "A thin line in the accent colour goes around it.", OpenLook.Outlined, null), ("Filled", "The whole row has the accent colour, and its words are white or black.", OpenLook.Filled, null), ("Shaded", "Only a shade of grey, a little stronger than under the pointer.", OpenLook.Shaded, null));

        form.Section("Time", words: "date dates calendar");
        form.Setting("Time format", Pair("Time format", "24-hour", "12-hour", draft.Hours != Hours.Twelve, v => { draft.Hours = v ? Hours.TwentyFour : Hours.Twelve; Preview(); }), "Everywhere in Correspo. A time you type is understood either way.", "clock hours am pm military 24 12 24h 12h");

        form.Section("Movement", words: "motion");
        form.Toggle("Animations", draft.Animations, v => draft.Animations = v, SystemParameters.ClientAreaAnimation ? null : "Animation effects are turned off in Windows, so Correspo stays still either way.", "motion effects transitions fade reduce").Id("Appearance.Animations");
        form.Toggle("Smooth scrolling", draft.SmoothScrolling, v => draft.SmoothScrolling = v, "Lists and pages glide to where the wheel sends them. This needs animations.", "scroll wheel mouse touchpad smoothing glide jump").Id("Appearance.SmoothScroll");
        form.Percent("Scrolling speed", draft.ScrollSpeed, .2, 3, v => draft.ScrollSpeed = v, "scroll wheel mouse touchpad fast slow").Id("Appearance.Scroll");
        form.Help("Try the wheel over the sample messages at the top.");

        form.Section("While an email loads", words: "loading waiting animation slow");
        var shown = new WaitView(() => draft.Waiting) { Height = 172 }.Id("Appearance.WaitSample"); var plate = new Border { Child = shown, BorderThickness = new(1), CornerRadius = new(Space.X2), Margin = new(0, Space.X2, 0, 0) }.Tint("Paper"); plate.SetResourceReference(Border.BorderBrushProperty, "Line");
        form.Choices("While an email loads", draft.Waiting, v => { draft.Waiting = v; shown.Show(); },
            ("Handwriting", "A few lines are written where the text will be, and light runs over them.", WaitLook.Handwriting, null), ("Envelope", "Correspo's envelope lies in the paper, and light brings out its colours.", WaitLook.Envelope, null));
        form.Add(plate, 0, Space.X2); waitSample = shown;
        form.Help("It also plays over the list and the open email when you press Get new mail. A click, a key or the wheel ends it.");
        // It moves only while someone looks at this page.
        plate.IsVisibleChanged += (_, _) => { if (plate.IsVisible) shown.Show(); else shown.End(); };

        form.Fitted = (side, width, height) =>
        {
            foreach (var g in grids) g.Columns = width < 560 ? ((int)g.Tag + 1) / 2 : (int)g.Tag;
            form.Place(sample, height >= 700, side); sample.Fit(width - side * 2);
        };
        return form;

        void Colours(string kind, string spoken, string? system, (string Title, IEnumerable<KeyValuePair<string, string>> Shades)[] sets, Func<string> get, Action<string> set, Func<string> custom, Action<string> keep)
        {
            string group = kind + Guid.NewGuid().ToString("N"), lower = spoken.ToLowerInvariant();
            var hex = new TextBox { Text = custom(), Width = 124, VerticalContentAlignment = VerticalAlignment.Center, Margin = new(Space.X1, 0, Space.X2, 0) }.Named($"Custom {lower} colour").Id(kind + ".Hex");
            var all = new StackPanel(); KeyboardNavigation.SetTabNavigation(all, KeyboardNavigationMode.Local);
            Swatch Add(string value, string name, Color? color, bool tall)
            {
                var s = new Swatch(group, kind, spoken, name, color, tall) { IsChecked = get() == value }.Id($"{kind}.{value}");
                s.Checked += (_, _) => { set(value); if (value != "Custom" && invalid.ContainsKey(hex)) hex.Text = custom(); Preview(); };
                return s;
            }
            var top = new WrapPanel { Margin = new(-Space.X2, 0, 0, Space.X1) };
            if (system != null) top.Children.Add(Add(system, "Match Windows", null, false));
            // The chip shows the colour exactly as it was typed or picked, whatever the theme then needs for text.
            var own = Add("Custom", "Custom", ColorOf(Palette.Valid(custom()) ? custom() : "#808080").Color, false);
            hex.TextChanged += (_, _) =>
            {
                string text = hex.Text.Trim(); if (text.Length == 6 && !text.StartsWith('#')) text = "#" + text;
                bool ok = Palette.Valid(text); Flag(hex, ok, "Appearance", "Enter the colour as # and six digits or letters A to F, such as #0D7497.");
                if (!ok || text.Equals(custom(), StringComparison.OrdinalIgnoreCase)) return;
                keep(text.ToUpperInvariant()); own.Colour = ColorOf(text).Color;
                if (own.IsChecked == true) Preview(); else own.IsChecked = true;
            };
            var choose = Btn($"Choose a custom {lower} colour", "Choose…", () => { if (Palette.Pick(this, ColorOf(custom()).Color) is { } c) { hex.Text = c; own.IsChecked = true; } }).Tint("Field").Id(kind + ".Choose");
            choose.SetResourceReference(MinHeightProperty, "TextControlThemeMinHeight");
            top.Children.Add(own); top.Children.Add(hex); top.Children.Add(choose);
            foreach (var (title, shades) in sets)
            {
                if (title.Length > 0) { var t = LabelText(title, "Sub", Type.Caption); t.Margin = new(0, Space.X2, 0, Space.X1); all.Children.Add(t); }
                int count = shades.Count(); var grid = new UniformGrid { Columns = count, Tag = count, Margin = new(-Space.X1, 0, -Space.X1, 0) };
                foreach (var (name, color) in shades) grid.Children.Add(Add(name, name, ColorOf(color).Color, true));
                // One stop for the keyboard. Arrow keys move inside.
                KeyboardNavigation.SetTabNavigation(grid, KeyboardNavigationMode.Once); KeyboardNavigation.SetDirectionalNavigation(grid, KeyboardNavigationMode.Contained);
                grids.Add(grid); all.Children.Add(grid);
            }
            form.Add(top); form.Add(all);
        }
        SlidingSelector Pair(string name, string first, string second, bool now, Action<bool> set)
        {
            var s = new SlidingSelector((first, first), (second, second)) { Width = PreferenceForm.FieldWidth, Motion = () => draft.Animations && SystemParameters.ClientAreaAnimation }.Named(name).Id("Appearance." + name);
            for (int i = 0; i < 2; i++) s.Part(i).Named($"{name}: {(i == 0 ? first : second)}").Id($"Appearance.{(i == 0 ? first : second)}").ToolTip = null;
            s.Set(now ? 0 : 1); s.Chosen += i => set(i == 0);
            return s;
        }
    }
    void Flag(TextBox box, bool ok, string page, string why)
    {
        if (ok) { if (invalid.Remove(box)) { box.ClearValue(Control.BorderBrushProperty); if (MessageText == why) Say(""); } return; }
        invalid[box] = (page, why); box.SetResourceReference(Control.BorderBrushProperty, "Problem"); Say(why, true);
    }
    TextBox Seconds(string page, string name, int value, Action<int> set)
    {
        var box = new TextBox { Text = value.ToString(CultureInfo.CurrentCulture), Width = 88, MaxLength = 3, VerticalContentAlignment = VerticalAlignment.Center }.Named(name);
        box.TextChanged += (_, _) =>
        {
            bool ok = int.TryParse(box.Text, NumberStyles.None, CultureInfo.CurrentCulture, out int n) && n <= 120;
            Flag(box, ok, page, "Enter a whole number of seconds from 0 to 120."); if (ok) set(n);
        };
        return box;
    }
    static StackPanel Unit(FrameworkElement field, string unit) { var t = LabelText(unit); t.Margin = new(Space.X2, 0, 0, 0); return Line(field, t); }

    // ---- Reading -----------------------------------------------------------------------------------------------------

    PreferenceForm BuildReading()
    {
        var form = new PreferenceForm();
        form.Section("When Correspo opens", true, "start launch begin first inbox latest last place left off");
        var begin = form.Choices("When Correspo opens", draft.StartWith, v => draft.StartWith = v, ("Show the latest mail in the Inbox", null, StartWith.Inbox, null), ("Go on where I left off", "The list, the open email and how far you had read.", StartWith.LastPlace, null)); begin[0].Id("Reading.Start.Inbox"); begin[1].Id("Reading.Start.Last");
        form.Section("Mark messages as read", true, "unread automatically seconds delay open");
        var wait = Seconds("Reading", "Seconds before a message counts as read", draft.MarkReadSeconds, v => draft.MarkReadSeconds = v).Id("Reading.Seconds");
        IReadOnlyList<RadioButton> when = null!;
        when = form.Choices("Mark as read", draft.MarkRead, v => { draft.MarkRead = v; if (v != MarkRead.AfterDelay && invalid.ContainsKey(wait)) wait.Text = draft.MarkReadSeconds.ToString(CultureInfo.CurrentCulture); },
            ("When I move on to another message", null, MarkRead.WhenLeaving, null),
            ("After it has been open for", null, MarkRead.AfterDelay, Unit(wait, "seconds")),
            ("Never automatically", "Mark messages yourself with Ctrl+Q and Ctrl+U.", MarkRead.Never, null));
        when[0].Id("Reading.WhenLeaving"); when[1].Id("Reading.AfterDelay"); when[2].Id("Reading.Never");
        wait.TextChanged += (_, _) => when[1].IsChecked = true;

        form.Section("Read receipts", words: "receipt confirmation sender opened ask always never");
        form.Help("Some senders ask to be told when you have read their message. A receipt goes only to the person who wrote it, never for junk mail, and never from a read-only mailbox.");
        var receipts = form.Choices("Read receipts", draft.ReadReceipts, v => draft.ReadReceipts = v,
            ("Ask me each time", null, ReadReceipts.Ask, null),
            ("Always send one", "When the message is marked as read.", ReadReceipts.Always, null),
            ("Never send one", null, ReadReceipts.Never, null));
        receipts[0].Id("Reading.ReceiptAsk"); receipts[1].Id("Reading.ReceiptAlways"); receipts[2].Id("Reading.ReceiptNever");

        form.Section("Message text", words: "email body");
        form.Percent("Zoom", draft.ReaderZoom, .5, 3, v => draft.ReaderZoom = v, "size larger smaller bigger magnify scale").Id("Reading.Zoom");
        form.Toggle("Show emails with a dark background in a dark theme", draft.DarkMessages, v => draft.DarkMessages = v,
            "In a dark theme an email gets a dark page and light text, as in Outlook, and pictures stay as they are. The sun and moon button above an email shows that one in its original colours. Printing and saving always use the original.",
            "mode night black white light colours colors invert message adapt").Id("Reading.Dark");

        form.Section("Pictures from the internet", words: "images photos remote download load trusted senders privacy tracking");
        FrameworkElement[] asking = [];
        form.Toggle("Download pictures automatically", draft.AutoPictures, v => { draft.AutoPictures = v; foreach (var e in asking) e.Show(!v); },
            "Loading a picture can tell the sender that you opened the message. In junk mail Correspo always asks first.", "images photos remote internet load show block privacy tracking").Id("Reading.Pictures");
        var always = form.Help("Correspo asks before it loads pictures. From these senders it loads them straight away."); always.Margin = new(0, Space.X3, 0, Space.X2);
        var people = form.Add(new StackPanel().Id("Reading.Trusted").Named("Trusted senders"));
        void ShowPeople()
        {
            people.Children.Clear();
            if (draft.TrustedImages.Count == 0) { people.Children.Add(Wrapped("No senders yet. Choose “Always from this sender” above a message to add one.", "Ink", Type.Body)); return; }
            foreach (var address in draft.TrustedImages.Order(StringComparer.OrdinalIgnoreCase))
            {
                var row = new DockPanel { Margin = new(0, Space.X1 / 2, 0, Space.X1 / 2) }; row.SetResourceReference(MinHeightProperty, "TextControlThemeMinHeight");
                var remove = Btn("Remove " + address, "Remove", () =>
                {
                    int at = people.Children.IndexOf(row); draft.TrustedImages.Remove(address); ShowPeople();
                    if (draft.TrustedImages.Count > 0) (((DockPanel)people.Children[Math.Min(at, people.Children.Count - 1)]).Children[0] as Button)?.Focus();
                }).Tint("Field").Id("Reading.Remove." + address); remove.ToolTip = null; remove.VerticalAlignment = VerticalAlignment.Center; remove.Margin = new(Space.X4, 0, 0, 0);
                var name = LabelText(address); name.ToolTip = address;
                row.DockIn(remove, Dock.Right); row.DockIn(name); people.Children.Add(row);
            }
        }
        ShowPeople(); asking = [always, people]; foreach (var e in asking) e.Show(!draft.AutoPictures);

        form.Section("Senders", words: "phishing safety security fake spoof fraud");
        form.Toggle("Point out a known name with a new address", draft.WatchSenders, v => draft.WatchSenders = v,
            "Anyone can write under any name. A line above the email says when somebody you write to seems to use another address, or when an address looks almost like one you know.", "warn warning impostor lookalike domain").Id("Reading.WatchSenders");

        form.Section("Files you save", words: "saved attachment file explorer foldera right click context menu name date sender");
        form.Help("While you save a file, two buttons beside its name add the date and the sender of its email. This is how they are written.");
        var sample = LabelText("", "Ink", Type.Body).Id("Reading.NameSample"); var own = new TextBox { Width = PreferenceForm.FieldWidth, Text = draft.NameDate }.Named("Your own way to write the date").Id("Reading.NameOwn"); FrameworkElement ownRow = null!;
        var today = Desk.Clock.GetLocalNow().DateTime; bool mine = !dates.Contains(draft.NameDate);
        void Sample() { var n = new Naming(today, "Nora Haddad", draft) { Dated = true, Signed = true }; sample.Text = n.Apply("Harbour plan.pdf"); }
        form.Setting("Date", PreferenceForm.Combo("Date in the name of a file", mine ? "" : draft.NameDate, v => { mine = v.Length == 0; ownRow.Show(mine); if (mine) { own.Text = draft.NameDate; own.Focus(); own.SelectAll(); } else draft.NameDate = v; Sample(); }, [.. dates.Select(d => (Naming.Written(today, d), d)), ("Your own…", "")]).Id("Reading.NameDate"), words: "format dashes year month day yyyymmdd");
        form.Setting("Your own", own, "yyyy or yy for the year, MM for the month, dd for the day, MMM for a short name. Between them a space, a dash, a dot, a comma or an underscore."); ownRow = (FrameworkElement)own.Parent; ownRow.Show(mine);
        own.TextChanged += (_, _) => { bool fits = Naming.Fits(own.Text.Trim()); if (fits) draft.NameDate = own.Text.Trim(); own.SetResourceReference(Control.ForegroundProperty, fits ? "Ink" : "Problem"); Sample(); };
        form.Setting("Place of the date", PreferenceForm.Combo("Place of the date", draft.NameDateLast, v => { draft.NameDateLast = v; Sample(); }, ("In front of the name", false), ("After the name", true)).Id("Reading.NamePlace"), words: "beginning end position");
        form.Setting("Between the parts", PreferenceForm.Combo("Between the parts", draft.NameGap, v => { draft.NameGap = v; Sample(); }, ("Spaces and a dash", NameGap.Mixed), ("Underscores", NameGap.Underscore), ("Dashes", NameGap.Dash), ("Spaces", NameGap.Space)).Id("Reading.NameGap"), words: "separator underscore dash space");
        form.Setting("Example", sample); Sample();

        if (FileMenu.Possible)
        {
            form.Toggle("Find the email a saved file came with", draft.FindEmails, v => draft.FindEmails = v,
                "[Experimental] Right-click a file in your file manager and choose “Show its email”. For this Correspo keeps a small private list on this PC, and adds one line with a meaningless code to the mark Windows gives every file from the internet. What is in your files is never touched. Switching it off deletes the list and removes the menu entry.",
                "attachment where from origin source track metadata tag").Id("Reading.FindEmails");
        }

        form.Section("Deleting", words: "delete remove");
        form.Toggle("Ask before deleting permanently", draft.ConfirmPermanentDelete, v => draft.ConfirmPermanentDelete = v, "Applies to Shift+Delete and to deleting from Deleted Items.", "confirm confirmation warn question").Id("Reading.Confirm");
        return form;
    }

    static readonly string[] dates = ["yyyyMMdd", "yyMMdd", "yyyy-MM-dd", "yyyy MM dd", "ddMMyyyy", "dd-MM-yyyy", "dd.MM.yyyy", "d MMM yyyy"];

    // ---- Notifications -----------------------------------------------------------------------------------------------

    PreferenceForm BuildNotices()
    {
        var form = new PreferenceForm(); var parts = new List<UIElement>(); void Follow() { foreach (var p in parts) p.IsEnabled = draft.Notifications; }
        T Of<T>(T field) where T : UIElement { parts.Add(field); return field; }
        form.Section("New mail", true, "arrives incoming");
        form.Toggle("Tell me when mail arrives", draft.Notifications, v => { draft.Notifications = v; Follow(); }, "While you are in another window, a small notice shows who wrote and the subject, and has a flag to press. It stays away during full-screen programs and presentations.",
            "notification notify alert popup toast banner").Id("Notices.Mail");
        form.Setting("For", Of(PreferenceForm.Combo("New mail that is announced", draft.NoticeFrom, v => draft.NoticeFrom = v, ("All new mail", NoticeFrom.Everyone), ("People I have written to", NoticeFrom.Known), ("Mail sent to me, not as a copy", NoticeFrom.Direct)).Id("Notices.From")), "Junk mail is never announced.", "who sender people cc important");
        Of(form.Toggle("Show how the text begins", draft.NoticeText, v => draft.NoticeText = v, "Switch this off if others can see your screen.", "preview privacy content").Id("Notices.Text"));
        Of(form.Toggle("Play a sound", draft.NoticeSound, v => draft.NoticeSound = v, "It is the sound Windows has for new mail, chosen in Windows' sound settings.", "audio beep noise ring").Id("Notices.Sound"));
        if (Desk.Connected && Desk.Work.Mailbox.Accounts.Where(a => a.Own).ToList() is { Count: > 1 } owners)
        {
            form.Section("Accounts", words: "mailbox account which");
            foreach (var o in owners)
                Of(form.Toggle(Desk.Pref.AccountNames.GetValueOrDefault(o.Id) is { Length: > 0 } name ? $"{name} ({o.Address.Address})" : o.Address.Address, !draft.QuietAccounts.Contains(o.Id), v => { draft.QuietAccounts.Remove(o.Id); if (!v) draft.QuietAccounts.Add(o.Id); }).Id("Notices.Account." + o.Id));
        }

        form.Section("When to be quiet", words: "do not disturb silent mute focus");
        form.Help("Mail still arrives and is counted. Only the notice and its sound stay away. Reminders of your own events always come.");
        var from = Of(Clock("Quiet from", draft.QuietFrom, v => draft.QuietFrom = v).Id("Notices.QuietFrom")); var to = Of(Clock("Quiet until", draft.QuietTo, v => draft.QuietTo = v).Id("Notices.QuietTo")); var between = LabelText("to"); between.Margin = new(Space.X2, 0, Space.X2, 0); var hours = Line(from, between, to);
        Of(form.Toggle("Quiet hours", draft.QuietHours, v => { draft.QuietHours = v; hours.IsEnabled = v; }, null, "night evening time schedule").Id("Notices.QuietHours")); form.Setting("From and to", hours); hours.IsEnabled = draft.QuietHours;
        var days = new WrapPanel(); var culture = CultureInfo.CurrentCulture.DateTimeFormat;
        for (int i = 0; i < 7; i++)
        {
            var d = (DayOfWeek)(((int)culture.FirstDayOfWeek + i) % 7); var b = new System.Windows.Controls.Primitives.ToggleButton { Content = culture.GetAbbreviatedDayName(d), Tag = d, Style = (Style)Application.Current.FindResource("Choice"), MinWidth = 52, Height = Metric.Field, Margin = new(0, 0, Space.X1, Space.X1), IsChecked = draft.QuietDays.Contains(d) }.Named(culture.GetDayName(d)).Id("Notices.Day." + d);
            b.Checked += (_, _) => { if (!draft.QuietDays.Contains(d)) draft.QuietDays.Add(d); }; b.Unchecked += (_, _) => draft.QuietDays.Remove(d); days.Children.Add(b);
        }
        form.Setting("Quiet all day on", Of(days), words: "weekend friday saturday sunday days off");
        Of(form.Toggle("During meetings", draft.QuietMeetings, v => draft.QuietMeetings = v, "While your calendar says that you are busy.", "calendar event call presentation").Id("Notices.Meetings"));
        var state = LabelText("", "Sub"); state.Margin = new(0, 0, Space.X3, 0); Button pause = null!;
        void Paused()
        {
            var now = Desk.Clock.GetLocalNow(); bool on = draft.PausedUntil is { } u && u > now; state.Text = on ? "Until " + Notices.Until(draft.PausedUntil!.Value, now) : ""; pause.Content = on ? "Resume" : "Pause"; pause.Named(on ? "Resume notices" : "Pause notices");
        }
        pause = Btn("Pause notices", "Pause", () =>
        {
            var now = Desk.Clock.GetLocalNow(); if (draft.PausedUntil > now) { draft.PausedUntil = null; Paused(); return; }
            Pop(pause, [Option("For an hour", () => { draft.PausedUntil = now.AddHours(1); Paused(); }), Option("Until tomorrow", () => { draft.PausedUntil = Notices.Morning(draft, now); Paused(); })]);
        }).Tint("Field").Id("Notices.Pause"); pause.ToolTip = null; form.Setting("Pause for a while", Of(Line(state, pause)), "The bell on a notice does the same.", "snooze hour tomorrow"); state.Timed(Paused, true);

        form.Section("Taskbar", words: "badge circle icon");
        form.Toggle("Show a circle while there is unread mail", draft.UnreadDot, v => draft.UnreadDot = v, "A small red circle on Correspo's button in the taskbar. When this is off, an orange one shows new mail until you look at Correspo.", "count badge unread number dot circle").Id("Notices.Count");
        if (Desk.Connected && Desk.Work.Can(Capability.Calendar))
        {
            var calendar = CalendarBook.For(Desk).State; form.Section("Reminders", words: "calendar event meeting alarm");
            form.Toggle("Remind me of events", remind ?? calendar.Remind, v => remind = v, "A small window comes up before an event begins, at the time that was chosen for it.", "calendar meeting alert").Id("Notices.Remind");
        }
        Follow(); return form;
        static ComboBox Clock(string name, string now, Action<string> set)
        {
            var times = Enumerable.Range(0, 48).Select(i => new TimeOnly(i / 2, i % 2 * 30)).Append(Notices.Time(now, 8)).Distinct().Order(); var box = PreferenceForm.Combo(name, Notices.Time(now, 8).ToString("HH:mm", CultureInfo.InvariantCulture), set, [.. times.Select(t => (Said(t), t.ToString("HH:mm", CultureInfo.InvariantCulture)))]); box.Width = 112;
            box.Timed(() => { foreach (ComboBoxItem item in box.Items) item.Content = Said(Notices.Time((string)item.Tag, 8)); }); return box;
            static string Said(TimeOnly t) => CalendarTime.Clock(DateTime.Today + t.ToTimeSpan());
        }
    }
    /// <summary>Kept with the calendar and not with the preferences, so it waits here for Save.</summary>
    bool? remind;

    // ---- Writing -----------------------------------------------------------------------------------------------------

    PreferenceForm BuildWriting()
    {
        var form = new PreferenceForm();
        form.Section("Font for new messages", true, "typeface default text");
        var look = new TextBlock { Text = "The quick brown fox jumps over the lazy dog.  أهلاً وسهلاً", TextWrapping = TextWrapping.Wrap }.Id("Writing.Sample"); look.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        void Look() { look.FontFamily = new(WritingFonts.With(draft.Font)); look.FontSize = draft.FontSize * 96 / 72; }
        (string, string)[] Fonts() => [.. WritingFonts.Offered.Append(draft.Font).Distinct().Select(f => (WritingFonts.Has(f) ? f : f + " (not on this PC)", f))];
        var font = PreferenceForm.Combo("Font", draft.Font, v => { draft.Font = v; Look(); }, Fonts()).Id("Writing.Font"); form.Setting("Font", font, words: "typeface family aptos install");
        // Office keeps Aptos to itself. Who wants to write in it gets it from Microsoft, and finds it in the list on coming back.
        var get = new Button { Style = (Style)Application.Current.FindResource("Link"), Content = LabelText("Get it free from Microsoft", "Accent", Type.Caption), Margin = new(Space.X1, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.Named("Get Aptos free from Microsoft").Id("Writing.Aptos");
        get.Click += (_, _) => Links.Browse(this, new(WritingFonts.AptosPage)); var lacks = new WrapPanel { Visibility = WritingFonts.Has(WritingFonts.Aptos) ? Visibility.Collapsed : Visibility.Visible };
        lacks.Children.Add(LabelText("Aptos, Outlook’s font, isn’t on this PC.", "Sub", Type.Caption)); lacks.Children.Add(get); form.Add(lacks, 0, Space.X2);
        Activated += (_, _) =>
        {
            if (lacks.Visibility != Visibility.Visible || !WritingFonts.Has(WritingFonts.Aptos)) return;
            lacks.Visibility = Visibility.Collapsed; PreferenceForm.Fill(font, draft.Font, Fonts()); Look();
        };
        form.Setting("Size", PreferenceForm.Combo("Font size", draft.FontSize, v => { draft.FontSize = v; Look(); }, sizes.Append(draft.FontSize).Distinct().Order().Select(s => (s.ToString("0.##", CultureInfo.CurrentCulture) + " pt", s)).ToArray()).Id("Writing.Size"), words: "points pt larger smaller");
        Look(); form.Add(look, Space.X2, Space.X1);

        form.Section("When I press Enter", words: "return line spacing gap paragraph empty blank new line");
        var next = form.Choices("When I press Enter", draft.ParagraphGap, v => draft.ParagraphGap = v,
            ("Go to the next line", "As in Outlook: press Enter twice to leave an empty line.", false, null),
            ("Leave a small space", "Every Enter begins a new paragraph with some space above it. Shift+Enter goes to the next line without it.", true, null));
        next[0].Id("Writing.NextLine"); next[1].Id("Writing.ParagraphGap");

        form.Section("Pasting", words: "paste clipboard copy formatting plain text keep source match");
        var paste = form.Choices("Pasting", draft.Paste, v => draft.Paste = v,
            ("Keep source formatting", "Fonts, colours and tables arrive as they were.", PasteMode.KeepSource, null),
            ("Match the message", "Bold, italic, lists, links and tables stay. Font, size and colour come from the message.", PasteMode.Merge, null),
            ("Text only", "Ctrl+Shift+V always pastes text only, whichever you choose here.", PasteMode.TextOnly, null));
        paste[0].Id("Writing.KeepSource"); paste[1].Id("Writing.Merge"); paste[2].Id("Writing.TextOnly");

        form.Section("Corrections", words: "autocorrect correct spelling grammar mistakes typos capital letters");
        form.Toggle("Begin sentences with a capital letter", draft.Capitals, v => draft.Capitals = v, "Also the days, the months and the word “I”. Undo takes a correction back, and Correspo then leaves that word alone.", "autocapitalise autocapitalize capitalisation sentence case first letter uppercase").Id("Writing.Capitals");
        form.Toggle("Put common typing mistakes right", draft.FixMistakes, v => draft.FixMistakes = v, "“Teh” becomes “the” as soon as you go on to the next word.", "autocorrect autocorrection typos spelling teh").Id("Writing.Mistakes");
        form.Toggle("Point out slips of grammar", draft.MarkGrammar, v => draft.MarkGrammar = v, "A blue line, as under “a hour” or “the the”. A right-click shows what it probably should be.", "grammar check underline blue wavy a an than then its it's").Id("Writing.Grammar");
        form.Section("Suggestions", words: "suggest complete completion predict autocomplete");
        var suggest = form.Toggle("Suggest words while I write", draft.SuggestWords, v => draft.SuggestWords = v, "Grey words after the caret show how you usually go on. Tab takes them, and typing on ignores them. They are learned from your own sent mail and stay on this PC.",
            "autocomplete completion predict prediction text grey ghost phrases typing learn tab").Id("Writing.Suggest");
        Button forget = null!; forget = Btn("Forget what was learned", "Forget what was learned", async () =>
        {
            if (Dialog.Ask(this, "Forget what was learned?", "Correspo forgets the words it learned from your sent mail, in every mailbox on this PC. After that it learns only from what you send from now on. This can't be undone.", "Forget", "Cancel") != 0) return;
            forget.IsEnabled = false; suggest.Focus(); bool done = await SuggestedWords.ForgetAsync(Desk); forget.Content = done ? "Forgotten" : "Forget what was learned"; forget.IsEnabled = !done; if (!done) Say("Not everything could be forgotten. Try again in a moment.", true);
        }).Tint("Field").Id("Writing.Forget"); forget.ToolTip = null;
        form.Setting("What was learned", forget, "Your sent mail itself stays as it is.", "forget delete clear reset privacy private learned words suggestions");

        form.Section("Drafts", words: "draft sync online phone outlook unfinished save");
        form.Toggle("Keep drafts in the mailbox too", draft.DraftsInMailbox, v => draft.DraftsInMailbox = v, "So you can go on with them on your phone or in Outlook. When this is off, new drafts stay on this PC.", "synchronise synchronize sync online cloud device continue").Id("Writing.DraftsOnline");

        form.Section("Sending", words: "send");
        form.Setting("Hold messages before sending", Unit(Seconds("Writing", "Seconds to hold before sending", draft.HoldSeconds, v => draft.HoldSeconds = v).Id("Writing.Hold"), "seconds"), "You can cancel during this time. With 0, a message leaves at once.", "delay undo cancel outbox wait");
        var keeper = form.Choices("Scheduled email", "Who sends an email you scheduled", "schedule send later delay delivery time off", draft.ScheduleHere, v => draft.ScheduleHere = v,
            ("Microsoft 365", "It goes out at its time even when this PC is off.", false, null), ("Correspo", "Correspo has to be open at that time. Accounts that aren't Microsoft's always work this way.", true, null));
        keeper[0].Id("Writing.ScheduleThere"); keeper[1].Id("Writing.ScheduleHere");
        var enter = form.Choices("Ctrl+Enter", "When I press Ctrl+Enter", "shortcut key keyboard", draft.CtrlEnterSends, v => draft.CtrlEnterSends = v,
            ("Send the message", null, (bool?)true, null), ("Do nothing", null, false, null), ("Ask me the first time", null, null, null));
        enter[0].Id("Writing.EnterSends"); enter[1].Id("Writing.EnterNothing"); enter[2].Id("Writing.EnterAsks");
        return form;
    }

    // ---- Keyboard ----------------------------------------------------------------------------------------------------

    PreferenceForm BuildKeyboard()
    {
        var form = new PreferenceForm(); bool first = true;
        foreach (var (title, keys) in KeyList.All)
        {
            form.Section(title, first, "shortcuts keys"); first = false;
            foreach (var k in keys)
            {
                // A row of its own for each shortcut, so the search can point at one.
                var row = new Grid { MinHeight = Space.X8 }; row.ColumnDefinitions.Add(new() { Width = new(224) }); row.ColumnDefinitions.Add(new());
                var chord = Wrapped(k.Label, "Sub", Type.Secondary); chord.Margin = new(0, Space.X1, Space.X4, Space.X1); chord.VerticalAlignment = VerticalAlignment.Top;
                var text = Wrapped(k.Text, "Ink", Type.Body); text.Margin = new(0, Space.X1 - 1, 0, Space.X1); text.VerticalAlignment = VerticalAlignment.Top;
                row.Children.Add(chord); row.Children.Add(text.At(0, 1));
                form.Add(row); form.Finds.Add(new(k.Label, k.Text, title + " shortcut key", row, Rank: 2));
            }
        }
        return form;
    }

    // ---- About -------------------------------------------------------------------------------------------------------

    /// <summary>What Correspo keeps on this PC to be quick. Clearing it counts at once and not with "Save changes", since nothing is chosen by it.</summary>
    PreferenceForm BuildStorage()
    {
        var form = new PreferenceForm(); var work = Desk.Work;
        TextBlock Amount(string id) { var t = LabelText("…", "Ink", Type.Body); t.Id(id); return t; }
        TextBlock mail = Amount("Storage.Mail"), files = Amount("Storage.Files"), pictures = Amount("Storage.Pictures"), said = Wrapped("", "Sub", Type.Caption); said.Id("Storage.Said"); AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
        form.Section("Copies on this PC", true, "cache space size how much");
        form.Help("Correspo keeps copies of what it has shown, so that it opens at once the next time. All of it can be fetched again.");
        form.Setting("Emails and the pictures in them", mail); form.Setting("Attachments you opened", files); form.Setting("Pictures from the internet", pictures);

        const string Stays = "Mail at your mail service, drafts, calendar, accounts and settings are never touched. Emails are fetched again when you open them, so the first time takes a moment longer.";
        Button? clear = null; var stays = Wrapped(Stays);
        async Task CountAsync() { var s = await work.Copies.SizesAsync(work.Life); (mail.Text, files.Text, pictures.Text) = (FileSize(s.Mail), FileSize(s.Files), FileSize(s.Pictures)); stays.Text = $"{Stays} The list of your mail and its search stay too ({FileSize(s.Index)})."; clear!.IsEnabled = s.All > 0; }
        async Task ClearAsync()
        {
            clear!.IsEnabled = false; said.Text = "Clearing…";
            try { long before = (await work.Copies.SizesAsync(work.Life)).All; await work.Copies.ClearAsync(work.Life); await CountAsync(); said.Text = $"Cleared. {FileSize(Math.Max(0, before - (await work.Copies.SizesAsync(work.Life)).All))} are free again."; }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is MailException or IOException or UnauthorizedAccessException or ObjectDisposedException or Microsoft.Data.Sqlite.SqliteException) { Desk.Record(ex); clear.IsEnabled = true; said.Text = "The copies could not be cleared. Try again in a moment."; }
        }
        clear = Btn("Clear copies", "Clear copies", () => _ = ClearAsync()).Tint("Field").Id("Storage.Clear"); clear.ToolTip = null; clear.IsEnabled = false;
        said.VerticalAlignment = VerticalAlignment.Center; said.Margin = new(Space.X3, 0, 0, 0); form.Add(Line(clear, said), Space.X3, Space.X2); form.Finds.Add(new("Copies on this PC", "Clear copies", "clear cache now delete empty free space", clear));
        form.Add(stays, 0, Space.X2);

        form.Section("Clear by itself", words: "automatic cache limit");
        form.Setting("Room for copies", PreferenceForm.Combo("Room for copies", draft.CopiesRoom, v => draft.CopiesRoom = v, [.. Copies.Rooms.Select(r => (FileSize((long)r << 20), r))]).Id("Storage.Room"), "When it is full, the oldest copies go first.", "maximum size limit cache");
        form.Setting("Clear older copies", PreferenceForm.Combo("Clear older copies", draft.CopiesDays, v => draft.CopiesDays = v, ("Only when the room is full", 0), ("After 30 days", 30), ("After 90 days", 90), ("After a year", 365)).Id("Storage.Age"), "Emails count from their date, attachments from when you last opened them.", "age days automatically cache");
        if (Updates.FromStore)
        {
            form.Section("If you uninstall Correspo", words: "remove delete drafts store");
            form.Help("This copy came from the Microsoft Store. Windows deletes what it wrote on this PC when you uninstall it. Drafts that aren't in the mailbox go with it, so send or copy those first. Everything at your mail service stays.");
        }
        async Task FirstAsync() { try { await CountAsync(); } catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException) { mail.Text = files.Text = pictures.Text = "–"; } }
        _ = FirstAsync(); return form;
    }

    AboutPage BuildAbout()
    {
        string folder = AppContext.BaseDirectory;
#if CHECKS
        folder = NoticesFolder ?? folder;
#endif
        return new AboutPage(Path.Combine(folder, "THIRD-PARTY-NOTICES.txt"), () => Desk.Report(), new UpdateRows(Desk.Updates, draft, () => main), () => { if (main is not { } m || !m.Desk.Connected) return; Close(); if (!IsVisible) m.ShowNews(News.Latest()); });
    }

    // ---- Accent ------------------------------------------------------------------------------------------------------

    /// <summary>Windows' own controls take the accent from Windows. In this window they follow the chosen one, so the preview is complete.</summary>
    void AccentControls() => Palette.Theme(Resources);
}

/// <summary>Version, architecture and the licences of everything Correspo is built with.</summary>
sealed class AboutPage : DockPanel, IPreferencePage
{
    /// <summary>What the search finds here before the page exists.</summary>
    internal static readonly Find[] Finds = [new("", "Version", "build architecture release number", Id: "About.Version"), new("", "What's new", "news changes release notes update features", Id: "About.News"), new("", "Updates", "check for updates automatically newer version upgrade latest release install restart", Id: "About.Updates"), new("", "Copy details for a problem report", "bug error crash support help feedback log diagnostics", Id: "About.Copy"), new("", "Third-party notices", "licence license licenses open source libraries credits legal", Id: "About.Notices")];
    readonly TextBox notices = new() { IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, FontFamily = Type.Mono, FontSize = Type.Caption, Padding = new(Space.X3), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
    readonly DockPanel body = new();
    readonly StackPanel head = new();
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    internal string Version { get; } = typeof(AboutPage).Assembly.GetName().Version?.ToString(3) ?? "";
    internal string Build { get; } = Describe(RuntimeInformation.ProcessArchitecture, RuntimeInformation.OSArchitecture);
    internal TextBox Notices => notices;
    readonly TextBlock said = Wrapped("", "Sub", Type.Caption);
    internal Task Loading { get; }

    internal static string Describe(Architecture program, Architecture windows)
    {
        static string Name(Architecture a) => a switch { Architecture.Arm64 => "ARM64", Architecture.X64 => "x64", Architecture.X86 => "x86", _ => a.ToString() };
        return program == windows ? $"Running natively on {Name(windows)}" : $"The {Name(program)} version, running through emulation on {Name(windows)}";
    }
    public AboutPage(string file, Func<string> report, UIElement updates, Action? news = null)
    {
        // The icon holds several sizes. The largest one stays sharp at every scale.
        var sizes = System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri("pack://application:,,,/Correspo;component/correspo.ico"), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames;
        var logo = new Image { Source = sizes.MaxBy(f => f.PixelWidth), Width = 48, Height = 48, Margin = new(0, 0, Space.X4, 0) };
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(LabelText("Correspo " + Version, "Ink", Type.Title, true).Id("About.Version"));
        text.Children.Add(Wrapped(Build).Id("About.Build")); text.Children.Add(Wrapped(RuntimeInformation.FrameworkDescription));
        var top = new DockPanel { Margin = new(0, 0, 0, Space.X6) }; top.DockIn(logo); if (news != null) { var fresh = Btn("What's new", "What's new in this version", news).Tint("Field").Id("About.News"); fresh.ToolTip = null; fresh.VerticalAlignment = VerticalAlignment.Center; top.DockIn(fresh, Dock.Right); } top.DockIn(text);
        var copy = Btn("Copy details for a problem report", "Copy details for a problem report", () => { }).Tint("Field").Id("About.Copy"); copy.ToolTip = null; copy.HorizontalAlignment = HorizontalAlignment.Left; copy.Margin = new(0, Space.X6, 0, Space.X2);
        copy.Click += (_, _) => { try { Clipboard.SetText(report()); said.Text = "Copied. Read it before you pass it on."; } catch (ExternalException) { said.Text = "Another program is using the clipboard. Try again."; } };
        said.Text = "Versions, settings and the last errors, without mail, names or addresses. Nothing is sent by itself."; said.Id("About.Said"); AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
        var help = new StackPanel(); help.Children.Add(copy); help.Children.Add(said); help.Margin = new(0, 0, 0, Space.X6);
        var title = LabelText("Third-party notices", "Ink", Type.Title, true); title.Margin = new(0, Space.X6, 0, Space.X3); AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        foreach (var part in new[] { top, Rule(), updates, Rule(), help, Rule(), title }) head.Children.Add(part);
        body.DockIn(head, Dock.Top);
        notices.Named("Third-party notices").Id("About.Notices"); notices.SetResourceReference(Control.ForegroundProperty, "Ink"); notices.Text = "Loading…";
        body.DockIn(notices); scroll.Content = body; this.DockIn(scroll);
        head.SizeChanged += (_, _) => Fill(); scroll.SizeChanged += (_, _) => Fill();
        Loading = LoadAsync(file);
    }
    async Task LoadAsync(string file)
    {
        try { notices.Text = await File.ReadAllTextAsync(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { notices.TextWrapping = TextWrapping.Wrap; notices.Text = "This copy of Correspo came without THIRD-PARTY-NOTICES.txt. The file belongs beside the program."; }
    }
    /// <summary>The notices take what the window leaves. In a low window they keep a height worth reading in, and the page scrolls.</summary>
    void Fill() => body.Height = Math.Max(scroll.ActualHeight - body.Margin.Bottom, head.ActualHeight + LeastNotices);
    const double LeastNotices = 200;
    public void Fit(double side, double width, double windowHeight) { body.Margin = new(side, 0, side, Space.X5); Fill(); }
}

/// <summary>What is so about newer versions, and what can be done about it. The switch and the buttons are there only for a copy that can update itself.</summary>
sealed class UpdateRows : StackPanel
{
    readonly TextBlock state = Wrapped("", "Ink", Type.Body);
    readonly Button check, restart;
    readonly Updates updates;
    /// <summary>Why Correspo did not restart. It gives way to the next thing that happens.</summary>
    string refused = "";
    bool leaving;
    public UpdateRows(Updates updates, Settings draft, Func<MainWindow?> main)
    {
        this.updates = updates; Margin = new(0, Space.X6, 0, Space.X6);
        var title = LabelText("Updates", "Ink", Type.Title, true); title.Margin = new(0, 0, 0, Space.X2); AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2); Children.Add(title);
        state.VerticalAlignment = VerticalAlignment.Center; state.Timed(Show).Id("About.Updates"); AutomationProperties.SetLiveSetting(state, AutomationLiveSetting.Polite);
        check = Btn("Check now", "Check now", () => _ = updates.LookAsync()).Tint("Field").Id("About.Check"); restart = Btn("Restart now", "Restart now", () => _ = RestartAsync(main())).Tint("Field").Id("About.Restart");
        var row = new DockPanel(); foreach (var b in new[] { check, restart }) { b.ToolTip = null; b.VerticalAlignment = VerticalAlignment.Center; b.Margin = new(Space.X4, 0, 0, 0); row.DockIn(b, Dock.Right); }
        row.DockIn(state); Children.Add(row);
        if (updates.Works)
        {
            var form = PreferenceForm.Switch("Check for updates automatically", draft.AutoUpdates, v => draft.AutoUpdates = v, "Correspo asks the page on GitHub where it is published, when it starts and once a day. Nothing about you or your mail is sent.").Id("About.Auto");
            Children.Add((FrameworkElement)form.Parent);
        }
        Loaded += (_, _) => { updates.Changed -= Show; updates.Changed += Show; Show(); }; Unloaded += (_, _) => updates.Changed -= Show;
        Show();
    }
    void Show()
    {
        if (updates.Stage != UpdateStage.Ready) refused = "";
        state.Text = refused.Length > 0 ? refused : updates.Text;
        check.Show(updates.Works && updates.Stage != UpdateStage.Ready); check.IsEnabled = updates.Stage is not (UpdateStage.Looking or UpdateStage.Fetching);
        restart.Show(updates.Stage == UpdateStage.Ready); restart.IsEnabled = !leaving;
    }
    async Task RestartAsync(MainWindow? main)
    {
        if (main == null || leaving) return;
        leaving = true; Show();
        try { refused = await updates.RestartAsync(main); } finally { leaving = false; Show(); }
    }
}

/// <summary>The real rows with a few invented messages, dressed in the draft's choices.</summary>
sealed class PreferenceSample : Border
{
    readonly VirtualList messages = new("MessageRow"), subjects = new("SubjectRow");
    readonly SlidingSelector filter = new(("All", "All"), ("Inbox", "Inbox"), ("Sent", "Sent")) { Width = 208, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(Space.X3, Space.X2, Space.X3, Space.X1) };
    readonly Border left = new(), right = new();
    readonly Grid grid = new();
    internal VirtualList Messages => messages;
    /// <summary>Its filled part carries the accent exactly as it was picked, as the one in the main window does.</summary>
    internal SlidingSelector Filter => filter;
    public PreferenceSample(DateTimeOffset now, Func<double> speed, Func<bool> motion, Func<bool> smooth)
    {
        this.Named("Sample of the mail view").Id("Appearance.Sample").Tint("Bar"); Padding = new(Space.X2); SetResourceReference(BorderBrushProperty, "Line");
        var people = new[] { ("Maya Lindqvist", "Print proof, spread 12", "The caption on the left page still names the old venue.", true, true), ("Omar Nasser", "رد: جدول التسليم", "شكراً، الموعد الجديد يناسبنا.", false, false), ("Ines Moreau", "Paper samples", "Three stocks are on their way to you, all uncoated.", false, true),
            ("Tobias Lang", "Invoice 2231", "Thanks, received and passed on for payment.", false, false), ("Maya Lindqvist", "Cover options", "I prefer the second one. The title has more room.", false, false), ("Ruth Okafor", "Friday’s call", "Could we start half an hour later?", true, false), ("Ines Moreau", "Delivery address", "The courier needs a phone number for the front desk.", false, false) };
        var rows = new Rows<MessageItem>(); int i = 0;
        rows.Replace(people.Select(p => new MessageItem(new MessageRow(new MessageHeader { Key = new("", "sample" + i), FolderId = "", From = new(p.Item1, "sample@correspo.example"), Subject = p.Item2, Preview = p.Item3, Unread = p.Item4, Received = now.AddHours(-3 * i++), AttachmentNames = p.Item5 ? ["Sample.pdf"] : [] }, "", ""), now)).ToList());
        var folders = new Rows<SubjectItem>();
        folders.Replace([Folder("Print proof, spread 12", 9, 1), Folder("جدول التسليم", 4, 0), Folder("Paper samples", 12, 0), Folder("Cover options", 6, 0)]);
        messages.ItemsSource = rows; this.Timed(() => { foreach (var row in rows) row.Refresh(); }); subjects.ItemsSource = folders; messages.SelectedIndex = 1; messages.Speed = subjects.Speed = speed; messages.Smooth = subjects.Smooth = smooth;
        messages.Named("Sample messages"); subjects.Named("Sample subjects"); filter.Named("Sample filter").Id("Appearance.SampleFilter"); filter.Motion = motion;
        for (int part = 0; part < 3; part++) filter.Part(part).ToolTip = null;
        // An illustration, so Tab passes over it. The wheel and the pointer work as in the main window.
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.None);
        var list = new DockPanel(); list.DockIn(filter, Dock.Top); list.DockIn(messages);
        left.Child = subjects; right.Child = list; left.Padding = right.Padding = new(0, Space.X1, 0, Space.X1); messages.VerticalAlignment = VerticalAlignment.Top; left.Tint("Parent"); right.Tint("Paper");
        grid.ColumnDefinitions.Add(new() { Width = new(212) }); grid.ColumnDefinitions.Add(new() { Width = new(Space.X2) }); grid.ColumnDefinitions.Add(new());
        grid.Children.Add(left); grid.Children.Add(right.At(0, 2)); Child = grid;
        SubjectItem Folder(string name, int count, int unread) => new(new SubjectFolder(name, name, count, unread, now, "", false));
    }
    public void Fit(double width) { bool both = width >= 520; left.Show(both); grid.ColumnDefinitions[0].Width = new(both ? 212 : 0); grid.ColumnDefinitions[1].Width = new(both ? Space.X2 : 0); }
    public void Restyle(Settings s, double hairline)
    {
        foreach (var b in new[] { left, right }) { b.CornerRadius = new(s.Rounded ? 11 : 0); b.BorderThickness = new(s.PanelOutlines ? hairline : 0); b.SetResourceReference(BorderBrushProperty, "Line"); }
        CornerRadius = new(s.Rounded ? 15 : 0); BorderThickness = new(s.PanelOutlines ? hairline : 0);
        if (messages.GetValue(MessageRowView.LookProperty) is not RowLook now || now.Compact != s.Compact) messages.SetValue(MessageRowView.LookProperty, new RowLook(s.Compact, false, SearchWords.None));
        // Whole rows only, two tall ones or three compact ones. The panel keeps its size, so nothing below it moves.
        // The list keeps four units between its rows and four at its end.
        double two = 2 * (new RowLook(false, false, SearchWords.None).Height + Space.X1) + Space.X1, three = 3 * (new RowLook(true, false, SearchWords.None).Height + Space.X1) + Space.X1, tools = filter.Height + filter.Margin.Top + filter.Margin.Bottom;
        messages.Height = s.Compact ? three : two; right.Height = Math.Max(two, three) + tools + right.Padding.Top + right.Padding.Bottom + 2 * hairline;
    }
}

/// <param name="Command">The mail command behind the chord, so a check can compare this list with what the keys really do.</param>
sealed record KeyRow(string Label, string Text, Key Key = Key.None, ModifierKeys Mods = 0, MailCommand? Command = null);

static class KeyList
{
    const ModifierKeys Ctrl = ModifierKeys.Control, Shift = ModifierKeys.Shift, Alt = ModifierKeys.Alt;
    public static readonly (string Title, KeyRow[] Keys)[] All =
    [
        ("Messages",
        [
            new("Ctrl+N", "New message", Key.N, Ctrl, MailCommand.New), new("Ctrl+R", "Reply", Key.R, Ctrl, MailCommand.Reply), new("Ctrl+Shift+R", "Reply All", Key.R, Ctrl | Shift, MailCommand.ReplyAll),
            new("Ctrl+Shift+F", "Forward", Key.F, Ctrl | Shift, MailCommand.Forward), new("Ctrl+Alt+F", "Forward as an attachment", Key.F, Ctrl | Alt, MailCommand.ForwardAsAttachment),
            new("Enter or Ctrl+O", "Open in its own window", Key.O, Ctrl, MailCommand.Open), new("Ctrl+Click or middle click", "Open in a new tab"), new("Ctrl+Shift+Click", "Add one email to the selection, or take it out"), new("Ctrl+Q", "Mark as read", Key.Q, Ctrl, MailCommand.MarkRead), new("Ctrl+U", "Mark as unread", Key.U, Ctrl, MailCommand.MarkUnread),
            new("Insert", "Flag for today, or mark complete", Key.Insert, 0, MailCommand.ToggleFlag), new("Delete or Ctrl+D", "Delete", Key.Delete, 0, MailCommand.Delete), new("Shift+Delete", "Delete permanently", Key.Delete, Shift, MailCommand.DeletePermanently),
            new("Backspace", "Archive", Key.Back, 0, MailCommand.Archive), new("Ctrl+Shift+V", "Move to a folder", Key.V, Ctrl | Shift, MailCommand.Move), new("Ctrl+Shift+Y", "Copy to a folder", Key.Y, Ctrl | Shift, MailCommand.Copy),
            new("Ctrl+Alt+J", "Junk, or not junk", Key.J, Ctrl | Alt, MailCommand.Junk), new("Ctrl+P", "Print", Key.P, Ctrl, MailCommand.Print), new("F12", "Save as a file", Key.F12, 0, MailCommand.SaveAs), new("Ctrl+Z", "Undo the last mail action, while no draft is on screen", Key.Z, Ctrl, MailCommand.Undo)
        ]),
        ("Getting around",
        [
            new("Ctrl+E or F3", "Search all mail"), new(MainWindow.ListSearchKeys, "Search the list on screen"), new("Esc", "Leave the search"), new("Ctrl+F or F4", "Find in the open email"), new("F6 or Shift+F6", "Next or previous pane"),
            new("Space or Shift+Space", "Page down or up in the open message, then go to the next or previous one"), new("Ctrl+1, Ctrl+2, Ctrl+3", "Mail, calendar, people"), new("Ctrl+Shift+I", "Inbox"), new("Ctrl+Shift+O", "Drafts"), new("Ctrl+Y", "Go to a folder"),
            new("Alt+Left, Alt+Right", "Back to where you were, and forward again"), new("Ctrl+W", "Close the tab on screen. A draft is kept"), new("F9", "Send and receive"), new("Ctrl+,", "Preferences")
        ]),
        ("Writing",
        [
            new("Tab or Right", "Take the suggested grey words"), new("Ctrl+Right", "Take one of them"), new("Ctrl+Enter", "Send"), new("Ctrl+S", "Save the draft now"), new("Esc", "Close and keep the draft"), new("Ctrl+Shift+B", "Choose people for To, Cc or Bcc from the address book"),
            new("Ctrl+B, Ctrl+I, Ctrl+U", "Bold, italic, underline"), new("Ctrl+H", "Highlight the selected text"),
            new("Ctrl+K", "Insert or edit a link"), new("Ctrl+Shift+V", "Paste as plain text"), new("Ctrl+Shift+L", "Bullets"), new("Ctrl+M", "Increase the indent"), new("Ctrl+L, Ctrl+E, Ctrl+R", "Align left, centre, right"),
            new("Ctrl+] or Ctrl+[", "Larger or smaller text"), new("Ctrl+Shift+> or Ctrl+Shift+<", "Larger or smaller text, one size of the list at a time"), new("Ctrl+Space", "Clear formatting"), new("Ctrl+Left Shift", "Left-to-right paragraph"), new("Ctrl+Right Shift", "Right-to-left paragraph"), new("Ctrl+Z or Ctrl+Y", "Undo or redo")
        ]),
        ("Calendar and meetings",
        [
            new("Ctrl+Shift+Q", "New meeting", Key.Q, Ctrl | Shift, MailCommand.NewMeeting), new("Ctrl+Alt+R", "Reply with a meeting", Key.R, Ctrl | Alt, MailCommand.ReplyWithMeeting),
            new("Ctrl+G", "Go to a date"), new("Ctrl+Left or Ctrl+Right", "Previous or next day, week or month"), new("Ctrl+Up or Ctrl+Down", "Previous or next week"), new("Ctrl+PageUp or Ctrl+PageDown", "Previous or next month"),
            new("Ctrl+Alt+1 to Ctrl+Alt+5", "Day, work week, week, month, agenda"), new("Ctrl+Shift+1 to Ctrl+Shift+9", "Show that number of days side by side. Ctrl+Shift+0 shows ten")
        ]),
        ("Rules",
        [
            new("Enter", "Edit the rule"), new("Space", "Turn the rule on or off"), new("Ctrl+D", "Duplicate the rule"), new("Ctrl+Up or Ctrl+Down", "Move the rule up or down, so it runs earlier or later"), new("Delete", "Delete the rule")
        ]),
        ("Preferences", [new("Ctrl+E, Ctrl+F or F3", "Search the settings"), new("Ctrl+Tab or Ctrl+Shift+Tab", "Next or previous page")])
    ];
}
