using System.Windows.Controls.Primitives;

namespace Correspo.Shell;

/// <summary>
/// The lines above the tools: From, To, Cc, Bcc and the subject with Send beside them, the ways out of the draft at the end of the first one and what became of it at the end of the last, and the notes under them all.
/// It decides which of them show, how they stand and how they scroll in a low window. What is written in them, and what becomes of it, is the draft's business.
/// </summary>
sealed class AddressLines
{
    readonly Desk desk; readonly Workspace work;
    readonly RecipientBox to, cc, bcc; readonly TextBox subject; readonly StackPanel bars;
    /// <summary>Send beside every line from the sender to the subject, and the words that name the lines under each other in one column. Lines that come and go keep their own row.</summary>
    readonly Grid form = new();
    readonly List<UIElement> fromLine = [], bccLine = [];
    readonly TextBlock saved = LabelText("", "Sub", Type.Caption), fromText = LabelText("");
    readonly Button from, send, later, showBcc, popOut, shut; readonly Grid sendPair; readonly Border sendGround = new() { IsHitTestVisible = false }; readonly TextBlock sendIcon, sendWord;
    readonly ScrollViewer above = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    readonly StackPanel strip, head = new();
    readonly Button discard;
    readonly List<TextBlock> labels = [];
    readonly Border subjectLine;
    /// <summary>The strip stands at the end of the first line wherever that line is long enough for both, in few words if need be, so it takes a row of its own only when it has to.</summary>
    bool beside = true, brief, terse, signed;
    /// <summary>Send stands beside all the lines. When they don't all fit it stands beside the people only, so that the lines can scroll and Send stays whole.</summary>
    bool parted;
    string told = "";
    bool showingBcc;
    /// <summary>What the buttons beside the lines start.</summary>
    internal required Action SendNow, PopOut, Shut, Discard; internal required Func<IEnumerable<Control>> SendMenu, FromMenu;
    /// <summary>Who the draft is from now, and why the mailbox doesn't take it, if it doesn't.</summary>
    internal required Func<Identity> Sender; internal required Func<string?> Refused;
    /// <summary>All of it as it goes into the header, what scrolls in there, and the lines without the notes.</summary>
    internal ScrollViewer View => above; internal StackPanel Head => head; internal Grid Form => form;
    /// <summary>The height of the lines and the notes if none of them had to scroll.</summary>
    internal double Wanted => head.Children.Cast<UIElement>().Sum(c => c.DesiredSize.Height);
    internal Button Send => send; internal FrameworkElement SendPiece => sendPair; internal string From => fromText.Text; internal string Told => told;
    Dispatcher Dispatcher => form.Dispatcher;

    /// <param name="bars">The notes. The draft fills them, and they scroll with the lines.</param>
    public AddressLines(Desk desk, Workspace work, RecipientBox to, RecipientBox cc, RecipientBox bcc, TextBox subject, StackPanel bars)
    {
        this.desk = desk; this.work = work; this.to = to; this.cc = cc; this.bcc = bcc; this.subject = subject; this.bars = bars;
        // One shaded header holds the addresses and the tools. Rows 1 to 5 are From, To, Cc, Bcc and Subject, each with a thin line under it; row 0 is for the strip where no line has room for it.
        form.Margin = new(Side, Space.X4, Side, Space.X3);
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) form.ColumnDefinitions.Add(new() { Width = width });
        for (int i = 0; i < 6; i++) form.RowDefinitions.Add(new() { Height = GridLength.Auto });
        T Put<T>(T element, int row, int column, List<UIElement>? line = null, int span = 1) where T : UIElement { form.Children.Add(element.At(row, column, span)); line?.Add(element); return element; }
        void Under(int row, List<UIElement>? line = null) { var rule = Rule(); rule.VerticalAlignment = VerticalAlignment.Bottom; rule.IsHitTestVisible = false; Put(rule, row, 1, line, 3); }
        void Label(string word, int row, List<UIElement>? line = null) { var t = LabelText(word, "Sub", Type.Secondary); t.VerticalAlignment = VerticalAlignment.Top; t.Margin = new(0, 0, Space.X5, 0); labels.Add(t); Put(t, row, 1, line); }

        var sendFace = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sendIcon = Symbol(Icons.Sent, "OnAccent", 20); sendIcon.HorizontalAlignment = HorizontalAlignment.Center;
        sendWord = LabelText("Send", "OnAccent", Type.Body, true); sendWord.HorizontalAlignment = HorizontalAlignment.Center; sendWord.Margin = new(0, Space.X1, 0, 0);
        sendFace.Children.Add(sendIcon); sendFace.Children.Add(sendWord);
        send = Btn("Send  Ctrl+Enter", sendFace, () => SendNow!(), "Part").Id("Compose.Send"); send.MinWidth = SendWide; send.Padding = new(Space.X1, Space.X2, Space.X1, 0);
        // One tall piece with Send in it and the other times at its foot. Nothing shows where the foot begins until the pointer is on it.
        later = Btn("Send at another time", Symbol(Icons.ChevronDown, "OnAccent", 10), () => { }, "Part").Named("Send later").Id("Compose.SendLater"); later.MinWidth = 0; later.Padding = new(0);
        later.Click += (_, _) => Pop(later, SendMenu!()); send.MouseRightButtonUp += (_, e) => { e.Handled = true; Pop(later, SendMenu!()); }; send.IsEnabledChanged += (_, _) => { later.IsEnabled = send.IsEnabled; sendPair!.Opacity = send.IsEnabled ? 1 : .38; };
        sendPair = Put(new Grid { Margin = new(0, 0, Space.X5, 0), VerticalAlignment = VerticalAlignment.Center }, 1, 0); sendPair.RowDefinitions.Add(new()); sendPair.RowDefinitions.Add(new() { Height = GridLength.Auto }); Grid.SetRowSpan(sendGround, 2); sendPair.Children.Add(sendGround.Tint("AccentFill")); sendPair.Children.Add(send); sendPair.Children.Add(later.At(1, 0));

        // From is the one label that opens something: the other senders. Its word is a label like the others, so it stands exactly above them. The button lies around it and keeps its place inside.
        fromText.TextTrimming = TextTrimming.CharacterEllipsis; fromText.VerticalAlignment = VerticalAlignment.Center; fromText.Margin = new(2, 0, Space.X2, 0);
        var fromPlace = LabelText("From", "Ink", Type.Secondary); fromPlace.Visibility = Visibility.Hidden; var fromArrow = Symbol(Icons.ChevronDown, "Sub", 8); fromArrow.Margin = new(Space.X1, 1, 0, 0);
        from = Put(Btn("Choose who this is from", Line(fromPlace, fromArrow), () => { }).Named("From").Id("Compose.From"), 1, 1, fromLine); from.Padding = new(5, 0, 5, 0); from.Margin = new(-6, 0, Space.X1, 1); from.HorizontalAlignment = HorizontalAlignment.Left; from.Click += (_, _) => Pop(from, FromMenu!());
        Label("From", 1, fromLine); labels[^1].IsHitTestVisible = false; labels[^1].SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        Put(fromText, 1, 2, fromLine); Under(1, fromLine);
        Label("To", 2); Put(to, 2, 2, null, 2); Under(2);
        // Bcc is asked for now and then, so it waits as a quiet link at the end of the Cc line.
        var bccWord = LabelText("Bcc", "Accent", Type.Secondary);
        // A line that was never shown has no place for the caret until it has been laid out once.
        showBcc = Btn("Add Bcc", bccWord, () => { showingBcc = true; Fields(); form.UpdateLayout(); bcc.Focus(true); }).Id("Compose.ShowBcc"); showBcc.Padding = new(Space.X2, 0, Space.X2, 0); showBcc.Margin = new(Space.X2, 0, 0, 1); showBcc.VerticalAlignment = VerticalAlignment.Top;
        showBcc.MouseEnter += (_, _) => bccWord.TextDecorations = TextDecorations.Underline; showBcc.MouseLeave += (_, _) => bccWord.TextDecorations = null;
        // The names first and the link after them, which is also the order Tab takes.
        showBcc.HorizontalAlignment = HorizontalAlignment.Right; var ccLine = new Grid(); ccLine.Children.Add(cc); ccLine.Children.Add(showBcc); showBcc.SizeChanged += (_, _) => Fields();
        Label("Cc", 3); Put(ccLine, 3, 2, null, 2); Under(3);
        Label("Bcc", 4, bccLine); Put(bcc, 4, 2, bccLine, 2); Under(4, bccLine);
        Label("Subject", 5);
        subject.Bare(); subject.FontSize = Type.Body; subject.Named("Subject").Id("Compose.Subject"); subject.FontWeight = FontWeights.SemiBold; subject.SpellCheck.IsEnabled = false; subject.VerticalContentAlignment = VerticalAlignment.Center;
        subject.SetResourceReference(Control.ForegroundProperty, "Ink"); subject.SetResourceReference(TextBoxBase.CaretBrushProperty, "Ink");
        // A subject copied as two lines stays whole, on one line.
        OneLine.Paste(subject, " ");
        // The line under the subject is the one between the addresses and the tools, so it has none of its own.
        // What became of the draft stands at the end of it. The subject is always one line and this always has its room there, so nothing moves when it comes and goes. Beside the names it pushed them into a second row.
        saved.Margin = new(Space.X3, 0, Space.X1, 0); saved.Id("Compose.Saved"); saved.VerticalAlignment = VerticalAlignment.Center; saved.TextAlignment = TextAlignment.Right; saved.IsHitTestVisible = true;
        var last = new DockPanel(); last.DockIn(saved, Dock.Right); last.DockIn(subject); subjectLine = new Border { Child = last, Background = Brushes.Transparent }; Put(subjectLine, 5, 2, null, 2);
        // At the end of the first line the three ways out of the draft. Added last, so Tab reaches Send and the addresses first.
        popOut = IconButton("Open in a separate window", Icons.OpenWindow, () => PopOut!(), size: Way).Id("Compose.PopOut");
        shut = IconButton("Close. The draft is kept  Esc", Icons.Close, () => Shut!(), size: Way).Id("Compose.Close");
        discard = IconButton("Discard draft", Icons.Delete, () => Discard!(), size: Way).Id("Compose.Discard").Red();
        strip = Line(discard, popOut, shut); strip.HorizontalAlignment = HorizontalAlignment.Right; strip.VerticalAlignment = VerticalAlignment.Top; Put(strip, 1, 3);
        // The sender's address ends where the strip begins.
        strip.SizeChanged += (_, _) => Fields(); form.SizeChanged += (_, e) => { if (e.WidthChanged) Fields(); };

        // A name that is carried from one line to another lands wherever it is let go in the header, in the line nearest to it. Words for the subject stay the subject's.
        RecipientBox.Landing(form, () => [to, cc, bcc], at => at != null && (at == subject || Ancestor<TextBox>(at) == subject));

        // Everything above the tools. In a very low window these lines scroll, so that the tools and some of the text are always there.
        head.Children.Add(form); head.Children.Add(bars); above.Content = head;
        // They move a whole line at a time, so none is left half in sight.
        above.ScrollChanged += (_, e) => { if (e.VerticalChange != 0) Step(e.VerticalChange > 0, true); Trim(); };
        int turned = 0;
        above.PreviewMouseWheel += (_, e) =>
        {
            if (above.ScrollableHeight <= 0.5) return;
            // A line with many names scrolls its own names first, while it can.
            if (Ancestor<ScrollViewer>(e.OriginalSource as DependencyObject) is { } inner && inner != above && (e.Delta < 0 ? inner.VerticalOffset < inner.ScrollableHeight - 0.5 : inner.VerticalOffset > 0.5)) return;
            // A touchpad tells of one move in many small parts. Only together are they a line.
            e.Handled = true; if (Math.Sign(turned) != Math.Sign(e.Delta)) turned = 0;
            turned += e.Delta; if (Math.Abs(turned) < 40) return; turned = 0; Step(e.Delta < 0, false);
        };
    }
    const double Side = ComposeView.Side;
    /// <summary>The glyphs of the three ways out of a draft. Larger than a tool's, because they stand alone and are looked for in a hurry.</summary>
    const double Way = 18;
    /// <summary>One line of the addresses.</summary>
    internal static double Slot => Metric.Compact ? 34 : 42;
    /// <summary>In a lower view the lines move closer together first, and in one as low as in the smallest main window they close up, before any of them goes out of sight.</summary>
    const double Low = 400, Middling = 580, Close = 28, Nearer = 34;
    bool close, nearer;
    double Row => close ? Close : nearer ? Math.Min(Nearer, Slot) : Slot;
    void Rows(double height)
    {
        close = height > 0 && height < Low; nearer = height > 0 && height < Middling; double row = Row;
        form.Margin = new(Side, close ? Space.X2 : nearer ? Space.X3 : Space.X4, Side, close || nearer ? Space.X2 : Space.X3);
        foreach (var t in labels) { t.Height = row; t.Padding = new(0, (row - 18) / 2, 0, 0); }
        foreach (var b in new[] { discard, popOut, shut }) { b.Height = Math.Min(row, 38); b.Width = Math.Max(Metric.IconButton, Math.Min(row, 38)); b.VerticalAlignment = VerticalAlignment.Center; b.Margin = new(close ? 0 : 2, 0, 0, 0); }
        strip.Height = row;
        from.Height = showBcc.Height = row - 1; subjectLine.Height = row;
        foreach (var box in new[] { to, cc, bcc }) { box.Close = close; box.Tall = row; }
        Fields();
    }
    /// <summary>The least the text itself is given. It gives way down to this before a line from the sender to the subject goes out of sight.</summary>
    internal const double TextLeast = 60;
    /// <summary>What the text keeps for itself before the notes under the subject and the files under the tools scroll.</summary>
    internal const double TextKept = 104;
    /// <summary>Beside the strip, From keeps at least this much of the sender's address: all but a very long one, and in few words the name alone.</summary>
    const double FromFull = 150, FromLeast = 40;
    /// <summary>The width of Send with its word, and in a page narrower than the last of these.</summary>
    const double SendWide = 84, SendNarrow = 64, Narrow = 400;
    /// <summary>A line shorter than this says "Saved" without the time.</summary>
    const double SavedShort = 300, SavedSign = 190;
    internal const string Unsaved = "Not saved yet";
    /// <summary>The room for the saved state, whatever it says at the moment.</summary>
    void SavedRoom() => saved.MinWidth = Math.Ceiling(signed ? Metric.Glyph : (terse ? new[] { "Saved", "Not saved" } : ["Saved " + CalendarTime.Clock(new(2026, 12, 28, 22, 58, 0)), Unsaved]).Max(t => UI.TextWidth(LabelText(t, "Sub", Type.Caption))));
    /// <summary>The draft has another height now.</summary>
    internal void Grew(double height) { if (close != height < Low || nearer != height < Middling) Rows(height); }
    /// <param name="corner">The corner of a button.</param>
    /// <param name="own">The draft has a window of its own.</param>
    internal void Restyle(double corner, bool own, double height)
    {
        // One piece as large as this has rounder corners than a button.
        double around = desk.Pref.Rounded ? 14 : corner; sendGround.CornerRadius = new(around); send.Resources["ControlRadius"] = new CornerRadius(around, around, 0, 0); later.Resources["ControlRadius"] = new CornerRadius(0, 0, around, around);
        // A window of its own has its own way to open and to close: the strip keeps only what the window lacks.
        popOut.Show(!own); shut.Show(!own);
        fromText.Height = double.NaN; Rows(height);
    }
    /// <summary>In few words where the line is short, and as a tick or a warning where the subject needs the room. The tip and a screen reader have all of it.</summary>
    internal void Tell(string text)
    {
        told = text; bool good = text.StartsWith("Saved ", StringComparison.Ordinal), bad = text == Unsaved; bool sign = signed && (good || bad);
        saved.Text = sign ? good ? Icons.Tick : Icons.Warning : !terse ? text : good ? "Saved" : bad ? "Not saved" : text;
        if (sign) saved.FontFamily = Type.Icons; else saved.ClearValue(TextBlock.FontFamilyProperty); saved.Named(text);
        saved.ToolTip = good && Refused() is { } why ? $"{text}, on this PC only. {why}" : saved.Text == text ? null : text;
    }
    /// <summary>What Send does: at once, or at the time the draft has.</summary>
    internal void ShowTime(DateTimeOffset? defer)
    {
        sendIcon.Text = defer == null ? Icons.Sent : Icons.Clock; sendWord.Text = defer == null ? "Send" : "Schedule"; send.ToolTip = defer is { } at ? $"Send {SendTimes.Words(at, work.Now)}  Ctrl+Enter" : "Send  Ctrl+Enter"; send.Named(sendWord.Text);
    }
    // On a short line the name stands for the address, so the tool tip says all of it.
    internal void ShowFrom()
    {
        var identity = Sender();
        var known = work.Named(identity.Address); string behalf = identity.SharedMailbox != null && identity.OnBehalf ? "  (on behalf of)" : "", whole = known + behalf;
        fromText.ToolTip = whole; fromText.Text = brief ? known.Display + behalf : whole;
    }
    /// <summary>Whether there is another sender to choose, or the one in use is a shared mailbox, which the writer should always see named.</summary>
    internal static bool Senders(IReadOnlyList<Account> accounts, Identity now) => accounts.Where(a => !a.Part).Sum(a => Math.Max(1, a.Identities.Count)) > 1 || now.SharedMailbox != null;
    /// <summary>From shows only where there is a choice of sender, and Bcc once it is asked for or filled.</summary>
    internal void Fields()
    {
        // A Bcc line that is shown stays for as long as the draft is open. Taking its last name off must not take the line from under the caret.
        bool b = showingBcc |= bcc.People.Count > 0 || bcc.Unresolved.Length > 0, f = Senders(work.Mailbox.Accounts, Sender());
        foreach (var e in bccLine) e.Show(b); showBcc.Show(!b); foreach (var e in fromLine) e.Show(f);
        // The strip needs no row for itself where the first line holds both: with the whole address, or with the name.
        double line = form.ActualWidth - form.ColumnDefinitions[0].ActualWidth - form.ColumnDefinitions[1].ActualWidth, ways = strip.ActualWidth;
        if (form.ActualWidth > 0 && strip.ActualWidth > 0)
        {
            // In a narrow page Send gives some of its width to the lines beside it. They are measured once it has.
            double wide = form.ActualWidth < Narrow ? SendNarrow : SendWide;
            if (send.MinWidth != wide) { send.MinWidth = wide; sendPair.Margin = new(0, 0, wide == SendWide ? Space.X5 : Space.X3, 0); Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Fields); }
            bool few = line - ways < FromFull;
            if (few != brief) { brief = few; ShowFrom(); }
            terse = line < SavedShort; signed = line < SavedSign; Tell(told); SavedRoom();
            beside = line - ways >= FromLeast;
        }
        int first = f ? 1 : 2; Grid.SetRow(strip, beside ? first : 0); Grid.SetColumn(strip, beside ? 3 : 0); Grid.SetColumnSpan(strip, beside ? 1 : 4);
        Grid.SetColumnSpan(fromText, beside ? 1 : 2);
        // Only the first row of names makes room for what stands at the end of its line.
        to.Kept = beside && !f ? strip.ActualWidth : 0; cc.Kept = b ? 0 : showBcc.ActualWidth + showBcc.Margin.Left;
        // Send is as tall as To, Cc and Subject are with one row each, and stands in the middle of the lines however tall they grow.
        Grid.SetRow(sendPair, first); Grid.SetRowSpan(sendPair, (parted ? 3 : 5) - first + 1); sendPair.Height = Row * (parted && !f ? 2 : 3); later.Height = Math.Round(sendPair.Height * .29);
    }
    /// <summary>The notes under the subject begin and end with everything else in the header.</summary>
    internal void BarsAir() { foreach (FrameworkElement bar in bars.Children) bar.Margin = new(Side, 0, Side, Space.X2); }

    // ---- In a low window ---------------------------------------------------------------------------------------------

    /// <summary>The lines above the tools as the blocks they scroll by, each named by its last line and measured from the top of them all. Send keeps the lines beside it together.</summary>
    List<(double Top, double End, FrameworkElement Line)> Blocks()
    {
        var all = new List<(double, double, FrameworkElement)>();
        var top = from.IsVisible ? (FrameworkElement)from : to;
        void Add(FrameworkElement first, FrameworkElement? last = null)
        {
            last ??= first; if (!first.IsVisible || !last.IsVisible || last.ActualHeight <= 0) return;
            all.Add((first.TranslatePoint(new(0, 0), head).Y, last.TranslatePoint(new(0, last.ActualHeight), head).Y, last));
        }
        if (!beside) Add(strip);
        if (parted) { Add(top, cc); Add(bcc); Add(subjectLine); } else Add(top, subjectLine);
        foreach (FrameworkElement bar in bars.Children) Add(bar);
        return all;
    }
    /// <summary>Where the lines may stand when they scroll: at rest, and then each with the start of a block at the very top, so that nothing is left of the one before it.</summary>
    static IEnumerable<double> Stops(List<(double Top, double End, FrameworkElement Line)> blocks) => blocks.Select((b, i) => i == 0 ? 0 : b.Top);
    /// <summary>
    /// Keeps the lines to the height they may have. The text gives way first: down to a few lines of it for the lines from the sender to the subject,
    /// less far for the notes under them. The files under the tools take what is left over above that, one row of them at the least. When that is not enough the lines scroll, and they end with a whole line, after Cc at the least, so that Send and the people are in sight.
    /// </summary>
    /// <param name="free">What is left for the lines and the text together.</param>
    /// <param name="shown">The draft has been laid out, so there is a height to share.</param>
    internal void Room(double free, bool shown)
    {
        bool apart = shown && form.DesiredSize.Height + TextLeast > free;
        if (apart != parted) { parted = apart; Fields(); head.UpdateLayout(); }
        double whole = Wanted, fold = double.PositiveInfinity, under = 0;
        if (shown && whole + TextKept > free)
        {
            // A line keeps a little air under it, so that the rule doesn't sit on it.
            var blocks = Blocks(); var ends = blocks.Select(b => b.End + Space.X1).ToList(); if (ends.Count > 0) ends[^1] = whole;
            int subjectAt = blocks.FindIndex(b => b.Line == subjectLine), peopleAt = parted ? blocks.FindIndex(b => b.Line == cc) : subjectAt;
            double kept = ends.LastOrDefault(e => e <= free - TextKept), bare = ends.Take(subjectAt + 1).LastOrDefault(e => e <= free - TextLeast), people = peopleAt < 0 ? 0 : ends[peopleAt];
            fold = Math.Max(kept, bare);
            if (fold >= whole - 0.5 && ends.Count > 0) fold = double.PositiveInfinity;
            else if (fold <= 0 || fold < people) fold = Math.Max(Metric.Field, free - TextLeast);
            // The last place to scroll to is the start of a line as well, with nothing under the last line if need be.
            if (!double.IsInfinity(fold) && blocks.Count > 0) { double end = whole - fold; under = Math.Max(0, Stops(blocks).Where(s => s >= end - 0.5).DefaultIfEmpty(end).First() - end); }
        }
        above.MaxHeight = fold; if (Math.Abs(head.Margin.Bottom - under) > 0.5) head.Margin = new(0, 0, 0, under);
        // Lines that changed their height under a scrolled view leave it between two of them.
        if (above.VerticalOffset > 0.5) Dispatcher.InvokeAsync(() => Step(false, true), DispatcherPriority.Loaded);
    }
    /// <summary>A line that reaches below the others in sight is not drawn in part. It waits whole, one step further down.</summary>
    void Trim()
    {
        double top = above.VerticalOffset, end = above.ScrollableHeight <= 0.5 ? 0 : Blocks().Select(b => b.End).LastOrDefault(e => e <= top + above.ViewportHeight + 0.5);
        head.Clip = end > top ? new RectangleGeometry(new(0, 0, head.ActualWidth, end)) : null;
    }
    /// <summary>Scrolls the lines to the start of a line: the next one that way, or after scrolling of another kind the nearest one that way.</summary>
    void Step(bool down, bool settle)
    {
        if (above.ScrollableHeight <= 0.5 || Blocks() is not { Count: > 0 } blocks) return;
        double at = above.VerticalOffset, last = above.ScrollableHeight, edge = settle ? -0.5 : 0.5;
        var stops = Stops(blocks).Where(s => s < last - 0.5).Append(last).ToList();
        double next = down ? stops.Where(s => s >= at + edge).DefaultIfEmpty(last).First() : stops.Where(s => s <= at - edge).DefaultIfEmpty(0).Last();
        if (Math.Abs(next - at) > 0.5) above.ScrollToVerticalOffset(next);
    }
}
