using System.Globalization;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;

namespace Correspo.Shell;

/// <summary>One line of the day per person, with the chosen time laid across it and the next time that suits everyone. Both ends of that time can be dragged, and so can the time as a whole.</summary>
public sealed class MeetingAvailability : StackPanel
{
    const int Opens = 8, Closes = 18, Ahead = 15, Most = 8;
    readonly CalendarBook book;
    readonly Grid rows = new();
    const double NameColumn = 152, HourLine = Space.X5, PersonLine = Space.X6 + 2;
    readonly TextBlock note = Wrapped("", "Sub", Type.Secondary);
    readonly Button next;
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(160) };
    CancellationTokenSource loading = new();
    (string Account, IReadOnlyList<MailAddress> People, DateTime Start, DateTime End, CalendarItem? Self, bool Suggest) asked;
    IReadOnlyDictionary<string, ResponseStatus> answers = new Dictionary<string, ResponseStatus>();
    /// <summary>What the lines of the box were built for, and what they show: a stretch of hours from <see cref="left"/>, with the chosen time from <see cref="a"/> to <see cref="b"/>.</summary>
    List<MailAddress> shown = []; readonly List<Track> tracks = []; readonly Span span; readonly TranslateTransform slide = new(); readonly TextBlock date = LabelText("", "Sub", Type.Caption);
    DateTime left, a, b, since, before; double hours = Closes - Opens + 2;
    /// <summary>The user chose another time on the strip or took the suggestion.</summary>
    public event Action<DateTime, DateTime>? Picked;
    internal string NoteText => note.Text;
    internal Button Next => next;
    internal (DateTime Start, DateTime End)? Suggestion { get; private set; }
    internal IReadOnlyDictionary<string, List<(DateTime Start, DateTime End, BusyStatus Status)>> Known { get; private set; } = new Dictionary<string, List<(DateTime, DateTime, BusyStatus)>>();
    internal Task Loading { get; private set; } = Task.CompletedTask;

    public MeetingAvailability(CalendarBook book)
    {
        this.book = book; span = new Span(this); rows.ColumnDefinitions.Add(new() { Width = new(NameColumn) }); rows.ColumnDefinitions.Add(new()); Children.Add(rows);
        next = Btn("Use the next time everyone is free", LabelText("", "Accent", Type.Secondary, true), () => { if (Suggestion is { } s) Picked?.Invoke(s.Start, s.End); }).Id("Availability.Next"); next.ToolTip = null; next.Padding = new(Space.X2, 0, Space.X2, 0); next.MinHeight = Metric.IconButton; next.Visibility = Visibility.Collapsed;
        var foot = new WrapPanel { Margin = new(0, Space.X1, 0, 0), MinHeight = Metric.IconButton }; note.Margin = new(0, 0, Space.X2, 0); note.VerticalAlignment = VerticalAlignment.Center; foot.Children.Add(note); foot.Children.Add(next); Children.Add(foot);
        settle.Tick += (_, _) => { settle.Stop(); Loading = LoadAsync(); };
        creep.Tick += (_, _) => Creep(); span.SizeChanged += (_, _) => span.Lay(false);
        Unloaded += (_, _) => { settle.Stop(); creep.Stop(); loading.Cancel(); }; this.Timed(Rewrite);
        AutomationProperties.SetLiveSetting(note, AutomationLiveSetting.Polite);
    }
    /// <param name="self">The event being edited. Its present time doesn't count as busy.</param>
    public void Show(string account, IReadOnlyList<MailAddress> people, DateTime start, DateTime end, CalendarItem? self, IReadOnlyDictionary<string, ResponseStatus>? known = null, bool suggest = true)
    {
        asked = (account, people.DistinctBy(p => p.Address, StringComparer.OrdinalIgnoreCase).ToList(), start, end, self, suggest); answers = known ?? new Dictionary<string, ResponseStatus>();
        // While a line is held, the pointer decides. What it chose comes back here and changes nothing.
        if (span.Held != null) return;
        if (tracks.Count > 0 && (start, end) != (a, b)) { Place(start, end); Judge(); }
        settle.Stop(); settle.Start();
    }
    async Task LoadAsync()
    {
        loading.Cancel(); loading = new(); var token = loading.Token; var (account, people, start, end, self, suggest) = asked;
        if (book.Provider is not { } calendar || people.Count == 0) { this.Show(false); return; }
        this.Show(true);
        try
        {
            var mine = book.Work.AccountOf(account); var from = start.Date.AddDays(-1); var zone = book.Zone;
            var everyone = (mine != null ? [mine.Address] : Array.Empty<MailAddress>()).Concat(people.Where(p => mine?.IsSelf(p.Address) != true)).ToList();
            var found = await calendar.AvailabilityAsync(account, everyone.Select(p => p.Address).ToList(), CalendarTime.At(from, zone), CalendarTime.At(from.AddDays(Ahead + 1), zone), token);
            if (token.IsCancellationRequested) return;
            var known = new Dictionary<string, List<(DateTime, DateTime, BusyStatus)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (address, slots) in found)
            {
                var list = slots.Select(s => (Start: CalendarTime.In(s.Start, zone).DateTime, End: CalendarTime.In(s.End, zone).DateTime, s.Status)).ToList();
                // One slot at the meeting's own time is the meeting itself.
                if (self != null && list.FindIndex(s => s.Start == self.Start && s.End == self.End) is >= 0 and var own) list.RemoveAt(own);
                known[address] = list;
            }
            // A line picked up in the meantime isn't pulled from under the pointer. Letting go asks again.
            if (span.Held != null) return;
            Known = known; since = from; shown = everyone; Place(start, end, true); Judge();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (ex is not MailException) book.Desk.Record(ex); rows.Children.Clear(); tracks.Clear(); note.Text = "Availability could not be loaded. " + Desk.Explain(ex); next.Show(false); }
    }
    /// <summary>The same picture with its times on the other clock.</summary>
    void Rewrite() { if (tracks.Count == 0) return; Place(a, b, true); Judge(); }
    void Judge()
    {
        var (everyone, start, end) = (shown, a, b);
        bool Taken(string address, DateTime a, DateTime b) => Known.TryGetValue(address, out var slots) && slots.Any(s => s.Status is not (BusyStatus.Free or BusyStatus.WorkingElsewhere) && s.Start < b && s.End > a);
        string Name(MailAddress p) => p.Address == everyone[0].Address && book.Work.AccountOf(asked.Account) != null ? "You" : p.Display;
        var busy = everyone.Where(p => Taken(p.Address, start, end)).Select(Name).ToList(); var blind = everyone.Where(p => !Known.ContainsKey(p.Address)).Select(Name).ToList();
        string Names(List<string> n) => n.Count == 1 ? n[0] : n.Count <= 3 ? string.Join(", ", n.Take(n.Count - 1)) + " and " + n[^1] : $"{n[0]}, {n[1]} and {n.Count - 2} others";
        var clear = everyone.Select(Name).Except(busy).Except(blind).ToList();
        string verdict = busy.Count > 0 ? Names(busy) + (busy.Count == 1 && busy[0] != "You" ? " is busy." : " are busy.") : clear.Count == 0 ? "" : blind.Count == 0 ? "Everyone is free." : clear.Count == 1 && clear[0] == "You" ? "You're free." : Names(clear) + (clear.Count == 1 ? " is free." : " are free.");
        note.Text = (verdict + (blind.Count > 0 ? $" No calendar information for {Names(blind)}." : "")).Trim(); Suggestion = null;
        if (busy.Count > 0 && asked.Suggest)
        {
            var length = end - start; var after = start > book.Now ? start : book.Now; var limit = since.AddDays(Ahead + 1);
            for (var t = after.Date.AddMinutes(Math.Ceiling(after.TimeOfDay.TotalMinutes / 30) * 30); t < limit; t = t.AddMinutes(30))
            {
                if (!book.Week.Working(t)) { t = t.Date.AddDays(1).AddMinutes(-30); continue; }
                if (t.Hour < Opens || length <= TimeSpan.FromHours(Closes - Opens) && t + length > t.Date.AddHours(Closes) || t.Hour >= Closes) continue;
                if (!everyone.Any(p => Taken(p.Address, t, t + length))) { Suggestion = (t, t + length); break; }
            }
            if (Suggestion == null) note.Text += " There is no shared free time in the next two weeks.";
        }
        next.Show(Suggestion != null);
        if (Suggestion is { } s) { var text = (blind.Count > 0 ? "Next free time: " : "Next time everyone is free: ") + CalendarTime.Range(s.Start, s.End, false, book.Today); ((TextBlock)next.Content).Text = text; next.Named(text + ". Use this time"); }
    }
    // ---- The chosen time ---------------------------------------------------------------------------------------------

    static readonly TimeSpan half = TimeSpan.FromMinutes(30);
    static DateTime Snap(DateTime t) => t.Date + half * Math.Round(t.TimeOfDay / half);
    bool Motion => (Window.GetWindow(this) as FrameWindow)?.Motion == true;
    /// <summary>Puts the lines at a time. The hours on screen stay as they are for as long as the time is among them.</summary>
    void Place(DateTime start, DateTime end, bool loaded = false)
    {
        (a, b) = (start, end); bool here = tracks.Count > 0 && start >= left && end <= left.AddHours(hours) && start < end;
        if (!here)
        {
            double first = Math.Min(Opens - 1, start.Hour), last = Math.Max(Closes + 1, end.Date > start.Date ? 24 : Math.Ceiling(end.TimeOfDay.TotalHours)); left = start.Date.AddHours(first); hours = last - first;
        }
        if (loaded) Draw(); else if (!here) Redraw();
        span.Lay(here && !loaded);
    }
    readonly DispatcherTimer creep = new() { Interval = TimeSpan.FromMilliseconds(110) };
    TimeSpan grip; double pointer;
    double Wide => Math.Max(1, span.ActualWidth);
    DateTime When(double x) => left.AddHours(x / Wide * hours);
    double X(DateTime t) => (t - left).TotalHours / hours * Wide;
    internal double PointOf(DateTime t) => X(t); internal Span Lines => span; internal (DateTime Start, DateTime End) Chosen => (a, b); internal DateTime FirstHour => left;
    internal void Hold(Part part, double x) { span.Held = part; pointer = x; before = a; length = b - a; grip = When(x) - (part == Part.End ? b : a); loading.Cancel(); settle.Stop(); }
    TimeSpan length;
    internal void DragTo(double x)
    {
        if (span.Held == null) return;
        pointer = x; Drag(); bool past = x < 0 || x > Wide; if (!past) creep.Stop(); else if (!creep.IsEnabled) creep.Start();
    }
    void Drag()
    {
        var at = When(Math.Clamp(pointer, 0, Wide)) - grip;
        // A press without a move leaves a time such as 10:10 as it is.
        if (!moved && Math.Abs((at - (span.Held == Part.End ? b : a)).TotalMinutes) < 5) return;
        moved = true; Take(span.Held!.Value, Snap(at));
    }
    bool moved;
    /// <summary>Moves one end, or the whole, to a time. A meeting is at least half an hour long and stays among the days that are known.</summary>
    void Take(Part part, DateTime at)
    {
        DateTime least = since, most = since.AddDays(Ahead + 1), start = a, end = b;
        if (part == Part.Start) { start = at; while (end - start < half) start -= half; if (start < least) start = least; }
        else if (part == Part.End) { end = at; while (end - start < half) end += half; if (end > most) end = most; }
        else { if (at < least) at = least; if (at + (b - a) > most) return; (start, end) = (at, at + (b - a)); }
        if ((start, end) == (a, b)) return;
        (a, b) = (start, end); span.Lay(true); date.Text = CalendarTime.Day(a.Date); Judge(); Picked?.Invoke(a, b);
    }
    /// <summary>The pointer is past the edge, so the hours move under the line in its place.</summary>
    void Creep()
    {
        int way = pointer < 0 ? -1 : pointer > Wide ? 1 : 0; if (way == 0 || span.Held == null) { creep.Stop(); return; }
        if (!Shift(way)) return; Drag();
    }
    bool Shift(int way)
    {
        var next = left + way * half; if (next < since || next.AddHours(hours) > since.AddDays(Ahead + 1)) return false;
        left = next; Redraw(); span.Lay(false); double step = Wide / hours / 2;
        if (Motion) slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(way * step, 0, creep.Interval)); return true;
    }
    internal void Release(bool undo = false)
    {
        if (span.Held == null) return; bool changed = moved; span.Held = null; moved = false; creep.Stop();
        if (undo && changed) { (a, b) = (before, before + length); Judge(); Picked?.Invoke(a, b); Place(a, b); }
        span.Lay(true); settle.Stop(); settle.Start();
    }
    /// <summary>One step with an arrow key: to the next half hour that way.</summary>
    internal void Nudge(Part part, int way)
    {
        var t = part == Part.End ? b : a; var at = way > 0 ? t.Date + half * (Math.Floor(t.TimeOfDay / half) + 1) : t.Date + half * (Math.Ceiling(t.TimeOfDay / half) - 1);
        Take(part, at); t = part == Part.End ? b : a; while ((t < left || t > left.AddHours(hours)) && Shift(way)) { }
        settle.Stop(); settle.Start();
    }

    // ---- Drawing -----------------------------------------------------------------------------------------------------

    void Redraw() { foreach (var t in tracks) { t.Left = left; t.Hours = hours; } date.Text = CalendarTime.Day(a.Date); }
    void Draw()
    {
        bool focus = span.IsKeyboardFocusWithin; rows.Children.Clear(); rows.RowDefinitions.Clear(); tracks.Clear(); var day = a.Date;
        rows.RowDefinitions.Add(new() { Height = new(HourLine) });
        Track Lined(Track t) { t.Left = left; t.Hours = hours; tracks.Add(t); return t; }
        rows.Children.Add(date); rows.Children.Add(Lined(new Track(null, slide, true)).At(0, 1)); date.Text = CalendarTime.Day(day);
        foreach (var (p, i) in shown.Take(Most).Select((p, i) => (p, i)))
        {
            rows.RowDefinitions.Add(new() { Height = new(PersonLine) }); var slots = Known.GetValueOrDefault(p.Address);
            var line = new DockPanel { Margin = new(0, 0, Space.X3, 0) };
            var status = answers.FirstOrDefault(x => p.Same(x.Key)).Value;
            if (status is ResponseStatus.Accepted or ResponseStatus.Tentative or ResponseStatus.Declined) { var s = MeetingBar.Mark(status, Type.Caption); s.Margin = new(Space.X1, 0, 0, 0); s.ToolTip = CalendarBook.Done(status); line.DockIn(s, Dock.Right); }
            var name = LabelText("", "Ink", Type.Secondary); name.Bidi(i == 0 && book.Work.AccountOf(asked.Account) != null ? "You" : p.Display); name.ToolTip = p.ToString(); line.DockIn(name);
            var track = Lined(new Track(slots, slide, false) { Cursor = Cursors.Hand });
            string said = slots == null ? "no information" : string.Join(", ", slots.Where(s => s.Start < day.AddDays(1) && s.End > day && s.Status != BusyStatus.Free).Select(s => $"{EventBlock.ShowAs(s.Status).ToLowerInvariant()} {CalendarTime.Clock(s.Start)}–{CalendarTime.Clock(s.End)}")) is { Length: > 0 } t ? t : "free all day";
            track.Named($"{name.Text}: {said}"); track.ToolTip = $"{name.Text}: {said}";
            track.MouseLeftButtonUp += (_, e) => { var at = When(e.GetPosition(track).X); at = at.Date + half * Math.Floor(at.TimeOfDay / half); Picked?.Invoke(at, at + (b - a)); };
            rows.Children.Add(line.At(i + 1)); rows.Children.Add(track.At(i + 1, 1));
        }
        int people = Math.Min(Most, shown.Count); Grid.SetRowSpan(span, people); rows.Children.Add(span.At(1, 1)); if (focus) span.Focused?.Focus();
        if (shown.Count <= Most) return;
        rows.RowDefinitions.Add(new() { Height = new(HourLine) }); rows.Children.Add(LabelText($"and {shown.Count - Most} more", "Sub", Type.Caption).At(Most + 1));
    }

    internal enum Part { Start, End, Whole }
    /// <summary>The chosen time laid across everybody's day: a band to move the meeting by, and a line at each end that changes it.</summary>
    internal sealed class Span : Canvas
    {
        readonly MeetingAvailability of; readonly Handle start, end, whole;
        public Part? Held { get; set; }
        /// <summary>The part that last had the keyboard.</summary>
        public Handle? Focused { get; private set; }
        public Handle this[Part part] => part switch { Part.Start => start, Part.End => end, _ => whole };
        public Span(MeetingAvailability of)
        {
            this.of = of; whole = new(this, Part.Whole); start = new(this, Part.Start); end = new(this, Part.End);
            foreach (var h in new[] { whole, start, end })
            {
                Children.Add(h);
                h.MouseLeftButtonDown += (_, e) => { h.Focus(); if (h.CaptureMouse()) of.Hold(h.Part, e.GetPosition(this).X); e.Handled = true; };
                h.MouseMove += (_, e) => { if (h.IsMouseCaptured) of.DragTo(e.GetPosition(this).X); };
                h.MouseLeftButtonUp += (_, e) => { h.ReleaseMouseCapture(); e.Handled = true; }; h.LostMouseCapture += (_, _) => { of.Release(); Light(); };
                h.MouseEnter += (_, _) => Light(); h.MouseLeave += (_, _) => Light(); h.LostKeyboardFocus += (_, _) => Light(); h.GotKeyboardFocus += (_, _) => { Focused = h; Light(); };
                h.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Escape && h.IsMouseCaptured) { of.Release(true); h.ReleaseMouseCapture(); e.Handled = true; }
                    if (e.Key is Key.Left or Key.Right && Keyboard.Modifiers == 0) { of.Nudge(h.Part, e.Key == Key.Left ? -1 : 1); e.Handled = true; }
                };
            }
            SizeChanged += (_, _) => { foreach (var h in Children.OfType<Handle>()) h.Height = ActualHeight; };
        }
        void Light() { foreach (var h in new[] { start, end }) h.Lit = h.IsMouseOver || h.IsMouseCaptured || h.IsKeyboardFocused || whole.IsMouseOver || whole.IsMouseCaptured || whole.IsKeyboardFocused; whole.Lit = whole.IsMouseOver || whole.IsMouseCaptured; }
        /// <param name="glide">Whether the lines run to their place or are simply there.</param>
        public void Lay(bool glide)
        {
            double from = of.X(of.a), to = of.X(of.b), width = ActualWidth; if (width <= 0) return; glide &= of.Motion && start.IsVisible;
            whole.Move(Math.Clamp(from, 0, width), Math.Max(0, Math.Clamp(to, 0, width) - Math.Clamp(from, 0, width)), glide); start.Move(from - Handle.Reach, 1, glide); end.Move(to - Handle.Reach, 1, glide);
            start.Show(from >= -.5 && from <= width + .5); end.Show(to >= -.5 && to <= width + .5);
            string keys = ". Left and right arrow keys change it by half an hour"; start.Named("Start of the meeting, " + CalendarTime.Clock(of.a) + keys); end.Named("End of the meeting, " + CalendarTime.Clock(of.b) + keys); whole.Named($"Time of the meeting, {CalendarTime.Range(of.a, of.b, false, of.book.Today)}. Left and right arrow keys move it by half an hour");
        }
    }
    /// <summary>A line at one end, wide enough to be caught with ease, or the band between both. It only ever moves and stretches as a drawing, so nothing around it is laid out again.</summary>
    internal sealed class Handle : FrameworkElement
    {
        public const double Reach = 7;
        readonly TranslateTransform at = new(); readonly ScaleTransform wide = new(1, 1); bool lit;
        public Part Part { get; }
        public bool Lit { get => lit; set { if (lit == value) return; lit = value; InvalidateVisual(); } }
        public double Place => (double)at.GetAnimationBaseValue(TranslateTransform.XProperty) + (Part == Part.Whole ? 0 : Reach);
        public Handle(Span owner, Part part)
        {
            Part = part; Width = part == Part.Whole ? 1 : Reach * 2; Focusable = true; FocusVisualStyle = null; Cursor = part == Part.Whole ? Cursors.SizeAll : Cursors.SizeWE; this.Id("Availability." + part);
            RenderTransform = part == Part.Whole ? new TransformGroup { Children = { wide, at } } : at;
        }
        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
        public void Move(double x, double width, bool glide)
        {
            Run(at, TranslateTransform.XProperty, x); if (Part == Part.Whole) Run(wide, ScaleTransform.ScaleXProperty, width);
            void Run(Animatable what, DependencyProperty property, double to)
            {
                // On its way there already.
                if (glide && (double)what.GetAnimationBaseValue(property) == to) return;
                double now = (double)what.GetValue(property); what.SetValue(property, to);
                what.BeginAnimation(property, glide && Math.Abs(now - to) > .1 ? new DoubleAnimation(now, to, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop } : null);
            }
        }
        protected override void OnRender(DrawingContext dc)
        {
            double h = ActualHeight; if (Part == Part.Whole) { dc.DrawRectangle(new SolidColorBrush(Palette.Of("Ink")) { Opacity = lit ? .14 : .08 }, null, new(0, 0, 1, h)); return; }
            dc.DrawRectangle(Brushes.Transparent, null, new(0, 0, ActualWidth, h)); double line = lit ? 4 : 2; dc.DrawRoundedRectangle(Res(IsKeyboardFocused ? "AccentMark" : "Ink"), null, new(Reach - line / 2, 0, line, h), line / 2, line / 2);
        }
    }

    /// <summary>The names of the hours, or one person's day under them.</summary>
    internal sealed class Track : Border
    {
        readonly Sheet sheet;
        public DateTime Left { set { sheet.Left = value; sheet.InvalidateVisual(); } }
        public double Hours { set { sheet.Hours = value; sheet.InvalidateVisual(); } }
        public Track(List<(DateTime Start, DateTime End, BusyStatus Status)>? slots, TranslateTransform slide, bool names)
        {
            sheet = new(slots ?? [], names) { RenderTransform = slide }; var inside = new Grid { ClipToBounds = true }; inside.Children.Add(sheet); Child = inside; if (names) { Background = Brushes.Transparent; return; }
            this.Tint("Field"); CornerRadius = new(3); Margin = new(0, 3, 0, 3); if (slots != null) return;
            var none = LabelText("No information", "Sub", Type.Caption); none.Padding = new(Space.X2, 0, Space.X2, 0); inside.Children.Add(new Border { Child = none, HorizontalAlignment = HorizontalAlignment.Left }.Tint("Field"));
        }
        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
        sealed class Sheet(List<(DateTime Start, DateTime End, BusyStatus Status)> slots, bool names) : FrameworkElement
        {
            public DateTime Left; public double Hours = 12;
            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight, hour = w / Hours; if (w <= 0) return;
                // An hour more on either side, for the moment in which the hours slide.
                double X(DateTime t) => Math.Clamp((t - Left).TotalHours, -1, Hours + 1) * hour; var first = Left.Date.AddHours(Math.Ceiling(Left.TimeOfDay.TotalHours) - 1); int step = (int)Math.Max(1, Math.Ceiling(46 / hour));
                if (names)
                {
                    var face = new Typeface(Type.Small, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal); double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                    for (var t = first; t < Left.AddHours(Hours + 1); t = t.AddHours(1))
                    {
                        if (t.Hour % step != 0) continue;
                        var text = new FormattedText(t.Hour == 0 ? CalendarTime.Day(t.Date) : DayClock.Hour(t), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 11, Res("Sub"), dpi);
                        // A name that an edge would cut stays away.
                        if (t < Left ? X(t) + text.Width <= 0 : X(t) + text.Width <= w || t > Left.AddHours(Hours)) dc.DrawText(text, new((t - Left).TotalHours * hour, 2));
                    }
                    return;
                }
                for (var t = first; t < Left.AddHours(Hours + 1); t = t.AddHours(1)) if (t != Left) dc.DrawRectangle(Res("Line"), null, new(Math.Round((t - Left).TotalHours * hour), 0, 1, h));
                foreach (var s in slots)
                {
                    double from = X(s.Start), to = X(s.End); if (to - from < 1 || s.Status == BusyStatus.Free) continue;
                    var fill = new SolidColorBrush(Palette.Of(s.Status == BusyStatus.OutOfOffice ? "ReplyPurple" : "AccentFill")) { Opacity = s.Status switch { BusyStatus.Tentative => .35, BusyStatus.WorkingElsewhere => .18, _ => .8 } };
                    dc.DrawRoundedRectangle(fill, null, new(from, 2, to - from, h - 4), 2, 2);
                }
            }
        }
    }
}
