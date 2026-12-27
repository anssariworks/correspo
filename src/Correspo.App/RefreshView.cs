using System.Windows.Media.Animation;

namespace Correspo.Shell;

/// <summary>
/// What plays over the messages and the open email while new mail is fetched because somebody asked for it. The left pane stays as it is.
/// In handwriting, every message in sight becomes a field with two lines, and so does the open email. With the envelope, both panes are one sheet, and the light brings its colours in for good.
/// It lies over what is there and takes no click: whoever goes on working ends it.
/// </summary>
sealed class RefreshView : Grid
{
    /// <summary>The size of the handwriting. It is the same in every field.</summary>
    const double Hand = .58;
    /// <summary>At least one whole pass, however quick the service is, and no more than this however slow.</summary>
    internal static readonly TimeSpan Least = TimeSpan.FromSeconds(1.35), Most = TimeSpan.FromSeconds(6);
    readonly DispatcherTimer end = new(); readonly List<Action> starts = []; Action? over; long begun; double round;
    internal bool Showing { get; private set; }
    /// <summary>Whether what it needs is still being fetched.</summary>
    bool waited;

    public RefreshView() { IsHitTestVisible = false; Visibility = Visibility.Collapsed; end.Tick += (_, _) => End(); }

    /// <summary>One pane it covers.</summary>
    /// <param name="Whole">The pane.</param>
    /// <param name="Part">Where the messages begin in it. The heading above them stays.</param>
    /// <param name="Rows">The messages in sight, or none for the open email.</param>
    public readonly record struct Pane(Rect Whole, Rect Part, IReadOnlyList<Rect> Rows, string Ground);

    /// <param name="round">The corners of the panes.</param>
    /// <param name="done">Called when it is over, whichever way.</param>
    public void Begin(WaitLook look, double round, Pane list, Pane? email, Action done)
    {
        End(); over = done; this.round = round; Children.Clear(); starts.Clear();
        if (look == WaitLook.Handwriting) Write(list, email); else Hold(list, email);
        Showing = waited = true; begun = App.Clock.ElapsedMilliseconds; Visibility = Visibility.Visible; BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        UpdateLayout(); foreach (var start in starts) start(); end.Interval = Most; end.Start();
    }
    /// <summary>The mail is there. The pass that has begun is still finished.</summary>
    public void Finish()
    {
        if (!Showing || !waited) return; waited = false;
        var rest = Least - TimeSpan.FromMilliseconds(App.Clock.ElapsedMilliseconds - begun); end.Stop(); if (rest <= TimeSpan.Zero) End(); else { end.Interval = rest; end.Start(); }
    }
    public void End()
    {
        end.Stop(); if (!Showing) return;
        Showing = waited = false; BeginAnimation(OpacityProperty, null); Visibility = Visibility.Collapsed; Children.Clear(); starts.Clear(); var tell = over; over = null; tell?.Invoke();
    }

    static T Put<T>(T element, Rect at) where T : FrameworkElement { element.Width = at.Width; element.Height = at.Height; element.HorizontalAlignment = HorizontalAlignment.Left; element.VerticalAlignment = VerticalAlignment.Top; element.Margin = new(at.X, at.Y, 0, 0); return element; }
    static double Round => ((CornerRadius)Application.Current.FindResource("ControlRadius")).TopLeft;
    Border Cover(Pane p) => Put(new Border { CornerRadius = p.Part.Top - p.Whole.Top < 1 ? new(round) : new(0, 0, round, round) }.Tint(p.Ground), p.Part);

    void Write(Pane list, Pane? email)
    {
        double pane = Metric.Pane, from = list.Whole.Left - 230 * Hand, to = (email ?? list).Whole.Right + 20; long seed = 4021;
        void Lines(Rect box, double left, double[] tops, double[] widths, double begin, string ground)
        {
            var lines = new Scribble[tops.Length]; double first = tops[0];
            for (int i = 0; i < tops.Length; i++) { seed = (seed * 31 + 7) % 99991 + 3; lines[i] = new(seed, Math.Max(40, widths[i] / Hand), 22 + (tops[i] - first) / Hand, begin + i * .07, .38); }
            var hand = Handwriting.InTheme(ground, Hand, lines); double x = box.Left + left, y = box.Top + first - 22 * Hand; hand.Margin = new(x, y, 0, 0); Children.Add(hand); starts.Add(() => hand.Start((from - x) / Hand, (to - x) / Hand, 1.5));
        }
        Border Field(Rect at) => Put(new Border { CornerRadius = new(Round) }.Tint("Field"), at);
        Children.Add(Cover(list)); int n = 0;
        foreach (var row in list.Rows)
        {
            // The fields keep a little air between them, as the messages do.
            var box = new Rect(row.X, row.Y + 3, row.Width, Math.Max(20, row.Height - 6)); if (box.Bottom > list.Part.Bottom) box.Height = Math.Max(0, list.Part.Bottom - box.Y); if (box.Height < 24) continue;
            Children.Add(Field(box)); double wide = box.Width - 36, part = .34 + (n * 37 % 23) / 100d, second = .62 + (n * 53 % 31) / 100d;
            if (row.Height < 52) Lines(box, 18, [row.Height / 2 + 1], [wide * second], n * .05, "Field");
            else if (box.Height > row.Height * .7) Lines(box, 18, [box.Height * .40, box.Height * .72], [wide * part, wide * second], n * .05, "Field");
            n++;
        }
        if (email is not { } open) return;
        Children.Add(Cover(open)); double inset = Space.X4; var head = new Rect(open.Part.X + inset, open.Part.Y + inset, open.Part.Width - 2 * inset, 50); var text = new Rect(head.X, head.Bottom + Space.X3, head.Width, 176); if (head.Width < 80 || text.Bottom > open.Part.Bottom - inset) return;
        double most = Math.Min(text.Width - 2 * pane, 560); Children.Add(Field(head)); Lines(head, pane, [31], [Math.Min(most, 320)], .1, "Field");
        Children.Add(Field(text)); Lines(text, pane, [36, 73, 110, 147], [most * .94, most * .86, most * .9, most * .42], .18, "Field");
    }

    void Hold(Pane list, Pane? email)
    {
        const double size = .74; var all = email is { } open ? Rect.Union(list.Whole, open.Whole) : list.Whole; string ground = (email ?? list).Ground; Color paper = Palette.Of(ground), ink = Palette.Of("Ink");
        var laid = new Laid(ink, Palette.IsDark);
        static Canvas Placed(Canvas c) { c.LayoutTransform = new ScaleTransform(size, size); c.HorizontalAlignment = HorizontalAlignment.Center; c.VerticalAlignment = VerticalAlignment.Center; c.Margin = new(0, 0, 0, 40); return c; }
        var pale = Placed(Envelope.Pale(paper, ink, Palette.IsDark)); var lit = Placed(Envelope.Lit()); var cover = Envelope.Reveal(pale, lit); cover.X = -20;
        var inside = new Grid { Clip = new RectangleGeometry(new(all.Size), round, round) }; inside.Children.Add(laid); inside.Children.Add(pale); inside.Children.Add(lit); Children.Add(Put(new Border { CornerRadius = new(round), Child = inside }.Tint(ground), all));
        starts.Add(() =>
        {
            cover.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-20, 420, TimeSpan.FromSeconds(.85)) { BeginTime = TimeSpan.FromSeconds(.2) });
            laid.Way.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-480, all.Width + 60, TimeSpan.FromSeconds(1.3)) { RepeatBehavior = RepeatBehavior.Forever });
        });
    }
}
