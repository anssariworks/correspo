using System.Globalization;
using System.Text;
using System.Windows.Media.Animation;
using Path = System.Windows.Shapes.Path;

namespace Correspo.Shell;

/// <summary>One line of the scribble: which hand, how wide, where its base line is, when it is begun and how long the writing takes.</summary>
readonly record struct Scribble(long Seed, double Width, double Y, double Begin, double Lasts);

/// <summary>A canvas that takes nothing from around it, neither a style nor a value. WPF then doesn't look into the app's styles for what lies on it, which only the window's own thread may read. So it can be made on any thread, as long as things are laid on it from the outside in.</summary>
class Apart : Canvas { public Apart() => InheritanceBehavior = InheritanceBehavior.SkipAllNext; }

/// <summary>
/// Small lines of handwriting that write themselves, with a light that then goes over them from left to right. Correspo shows it wherever something is on its way: while it starts,
/// while an email's text arrives, and in the introduction where the first email will be. It takes its colours when it is made, so it can also live in the launch window, away from the app's own thread.
/// </summary>
sealed class Handwriting : Apart
{
    internal static readonly Scribble[] Letter = [new(48271, 452, 22, 0, .7), new(9173, 424, 58, .6, .7), new(2711, 196, 94, 1.2, .4)];
    readonly List<(RectangleGeometry Seen, Scribble Line)> written = []; readonly TranslateTransform way = new(-460, 0); readonly double last;

    /// <param name="rest">The colour of the lines themselves.</param>
    /// <param name="follow">The light one behind the bright edge of the light.</param>
    /// <param name="edge">The bright edge, which goes ahead.</param>
    public Handwriting(Color rest, Color follow, Color edge, double scale, params Scribble[] lines)
    {
        IsHitTestVisible = false; HorizontalAlignment = HorizontalAlignment.Left; VerticalAlignment = VerticalAlignment.Top;
        Width = lines.Max(l => l.Width) * scale; Height = (lines.Max(l => l.Y) + 14) * scale; last = lines.Max(l => l.Width) + 18;
        var light = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new(0, 0), EndPoint = new(210, 26), Transform = way };
        light.GradientStops = [new(rest, 0), new(follow, .38), new(edge, .62), new(rest, 1)];
        foreach (var l in lines)
        {
            var words = Geometry.Parse(Hand(l.Seed, l.Width, l.Y)); words.Freeze(); var seen = new RectangleGeometry(Whole(l)); written.Add((seen, l));
            Children.Add(new Path { Data = words, Stroke = light, StrokeThickness = 1.75, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Clip = seen, RenderTransform = new ScaleTransform(scale, scale) });
        }
    }
    /// <summary>Grey lines on this paper, and a light in the accent.</summary>
    public static Handwriting In(Color paper, Color ink, Color accent, bool dark, double scale, params Scribble[] lines) =>
        new(Mix(paper, ink, dark ? .30 : .34), Mix(accent, Colors.White, dark ? .25 : .42), dark ? Mix(accent, Colors.White, .78) : accent, scale, lines);
    /// <summary>In the colours of the theme, on the shade of the pane it lies in.</summary>
    public static Handwriting InTheme(string ground, double scale = .68, params Scribble[] lines) => In(Palette.Of(ground), Palette.Of("Ink"), Palette.Of("Accent"), Palette.IsDark, scale, lines.Length > 0 ? lines : Letter);

    /// <summary>Writes the lines and lets the light run. Until then, and after Stop, they stand there whole.</summary>
    public void Start() => Start(-230, last, Math.Max(1.2, last / 280));
    /// <param name="from">Where the light comes from and goes to, counted from this line's own beginning. Lines in several places share one light when each counts from its own.</param>
    public void Start(double from, double to, double seconds)
    {
        foreach (var (seen, l) in written)
        {
            Rect all = Whole(l), none = all with { Width = 0 }; var k = new RectAnimationUsingKeyFrames();
            k.KeyFrames.Add(new DiscreteRectKeyFrame(none, TimeSpan.Zero)); k.KeyFrames.Add(new DiscreteRectKeyFrame(none, TimeSpan.FromSeconds(l.Begin))); k.KeyFrames.Add(new SplineRectKeyFrame(all, TimeSpan.FromSeconds(l.Begin + l.Lasts), new KeySpline(.45, .1, .55, .95)));
            seen.BeginAnimation(RectangleGeometry.RectProperty, k);
        }
        way.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever });
    }
    public void Stop() { foreach (var (seen, _) in written) seen.BeginAnimation(RectangleGeometry.RectProperty, null); way.BeginAnimation(TranslateTransform.XProperty, null); }
    /// <summary>How far the light has gone.</summary>
    internal double Light => way.X;
    static Rect Whole(Scribble l) => new(-6, l.Y - 34, l.Width + 16, 64);
    internal static Color Mix(Color a, Color b, double part) => Color.FromRgb((byte)(a.R + (b.R - a.R) * part), (byte)(a.G + (b.G - a.G) * part), (byte)(a.B + (b.B - a.B) * part));
    /// <summary>Handwriting nobody can read: words of loops whose height, width and slant drift as a hand's do. The same number always writes the same line.</summary>
    static string Hand(long seed, double width, double y)
    {
        double Next() => (seed = seed * 16807 % 2147483647) / 2147483647d; static string N(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        double x = 2; var d = new StringBuilder();
        while (x < width - 30)
        {
            int letters = 3 + (int)(Next() * 6); d.Append(CultureInfo.InvariantCulture, $"M{N(x)},{N(y)}");
            for (int i = 0; i < letters && x < width - 8; i++)
            {
                double k = Next(), w = 6.5 + Next() * 3.5, h = k > .82 ? 17 + Next() * 4 : k < .12 ? -9 : 6.5 + Next() * 2.2, b = y + (Next() - .5) * 1.3;
                d.Append(k > .55 || k < .12
                    ? $"C{N(x + w * .9)},{N(b - h * .35)} {N(x + w * 1.05)},{N(b - h)} {N(x + w * .55)},{N(b - h)} C{N(x + w * .1)},{N(b - h)} {N(x + w * .25)},{N(b + .6)} {N(x + w)},{N(b)}"
                    : $"C{N(x + w * .3)},{N(b - h * 1.1)} {N(x + w * .62)},{N(b - h * 1.1)} {N(x + w * .6)},{N(b - 1)} C{N(x + w * .7)},{N(b + 1)} {N(x + w * .85)},{N(b)} {N(x + w)},{N(b - 1)}");
                x += w;
            }
            x += 9 + Next() * 5;
        }
        return d.ToString();
    }
}
