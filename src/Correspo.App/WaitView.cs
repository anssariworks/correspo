using System.Windows.Media.Animation;

namespace Correspo.Shell;

/// <summary>What stands where an email's text will be, while the text is still on its way.</summary>
public enum WaitLook { Handwriting, Envelope }

/// <summary>
/// The wait for an email's text, in one of two looks: a few small lines of handwriting where the first lines will stand, or the envelope of the app's icon in the paper.
/// Light goes over either from left to right. It is made when it is first needed, and nothing of it runs once the text is there.
/// </summary>
sealed class WaitView : Grid
{
    readonly DispatcherTimer patience = new() { Interval = TimeSpan.FromMilliseconds(170) }; readonly Func<WaitLook> choice; string built = ""; readonly List<Action> starts = [], stops = [];

    /// <summary>Whether it is on screen.</summary>
    internal bool Showing { get; private set; }
    internal bool Moving { get; private set; }

    public WaitView(Func<WaitLook> choice)
    {
        this.choice = choice; ClipToBounds = true; IsHitTestVisible = false; Visibility = Visibility.Collapsed;
        patience.Tick += (_, _) => { patience.Stop(); Show(); };
        // The light crosses the whole width, however wide the pane has become.
        SizeChanged += (_, e) => { if (Moving && e.WidthChanged && choice() == WaitLook.Envelope) Move(); };
        Unloaded += (_, _) => End();
    }

    /// <summary>The text isn't there yet. Most emails are quicker than this waits before it shows itself.</summary>
    public void Begin() { if (Showing) return; patience.Stop(); patience.Start(); }
    public void End()
    {
        patience.Stop(); if (!Showing) return;
        Showing = Moving = false; foreach (var stop in stops) stop(); BeginAnimation(OpacityProperty, null); Visibility = Visibility.Collapsed;
    }
    public void Show()
    {
        Build(); Showing = true; Moving = false; Visibility = Visibility.Visible;
        if (Scrolling.Motion) { BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))); Move(); }
    }
    void Move() { Moving = true; UpdateLayout(); foreach (var start in starts) start(); }
    void Build()
    {
        var look = choice(); string wanted = $"{look} {Palette.Hex("Paper")} {Palette.Hex("Accent")} {Metric.ReaderText}"; if (built == wanted) return;
        foreach (var stop in stops) stop(); Children.Clear(); starts.Clear(); stops.Clear(); built = wanted;
        if (look == WaitLook.Handwriting) Write(); else Hold();
    }
    void Run(IAnimatable on, DependencyProperty what, Func<AnimationTimeline> how) { starts.Add(() => on.BeginAnimation(what, how())); stops.Add(() => on.BeginAnimation(what, null)); }

    void Write()
    {
        var hand = Handwriting.InTheme("Paper"); hand.Margin = new(Metric.ReaderText, 20, 0, 0); Children.Add(hand); starts.Add(hand.Start); stops.Add(hand.Stop);
    }

    // ---- The envelope in the paper ----
    void Hold()
    {
        static AnimationTimeline Pass(double from, double to) { var k = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(2.8) }; k.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.Zero)); k.KeyFrames.Add(new SplineDoubleKeyFrame(to, TimeSpan.FromSeconds(2.5), new KeySpline(.35, .2, .65, .8))); return k; }
        var laid = new Laid(Palette.Of("Ink"), Palette.IsDark); Children.Add(laid); Run(laid.Way, TranslateTransform.XProperty, () => Pass(-520, laid.ActualWidth + 60));

        const double size = .58;
        static Canvas Placed(Canvas c) { c.LayoutTransform = new ScaleTransform(size, size); c.HorizontalAlignment = HorizontalAlignment.Center; c.VerticalAlignment = VerticalAlignment.Center; c.Margin = new(0, 0, 0, 40); return c; }
        Children.Add(Placed(Envelope.Pale(Palette.Of("Paper"), Palette.Of("Ink"), Palette.IsDark))); var lit = Placed(Envelope.Lit());
        static Color Clear(byte a) => Color.FromArgb(a, 0, 0, 0);
        // One light for both: it is over the envelope when it is over the lines behind it. The envelope is drawn on its own grid of 256, so the way is counted in that.
        var over = new TranslateTransform(-2000, 0); lit.OpacityMask = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new(0, 0), EndPoint = new(420 / size, 90 / size), Transform = over, GradientStops = [new(Clear(0), 0), new(Clear(150), .28), new(Clear(255), .4), new(Clear(255), .6), new(Clear(150), .72), new(Clear(0), 1)] };
        Children.Add(lit); Run(over, TranslateTransform.XProperty, () => { double start = (laid.ActualWidth - 256 * size) / 2 - (laid.ActualHeight - 256 * size - 40) / 2 * 90 / 420; return Pass((-520 - start) / size, (laid.ActualWidth + 60 - start) / size); });
    }
}
