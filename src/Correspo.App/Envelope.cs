using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace Correspo.Shell;

/// <summary>The envelope of the app's icon in its parts, on a grid of 256: in soft greys, or in its colours. Both have the same shapes and neither has a line around it, so one can turn into the other.</summary>
static class Envelope
{
    // Where the front lies behind the steps it stands back a little, so that no blue edge shows around them.
    const string Back = "M10,112 Q10,96 22,87 L98,27 Q128,3 158,27 L234,87 Q246,96 246,112 V152 H10 Z", Letter = "M38,74 Q38,54 58,54 H198 Q218,54 218,74 V310 H38 Z",
        Front = "M8,116 Q8,97 24,107 L106,163 Q128,178 150,163 L232,107 Q248,97 248,116 V165 L246.6,168 V216 Q246.6,242.6 220,242.6 H126 L121,244 H36 Q8,244 8,216 Z",
        First = "M101,244 Q118,244 118,227 V210 Q118,194 134,194 H171 V244 Z", Second = "M136,244 Q153,244 153,227 V191 Q153,175 169,175 H205 V244 Z", Third = "M171,244 Q188,244 188,227 V172 Q188,156 204,156 H248 V216 Q248,244 220,244 Z";

    /// <summary>The same lights and darks as in the colours, in shades between the paper and the ink.</summary>
    /// <param name="rise">Moves the letter out of the envelope.</param>
    /// <param name="letter">What stands on the letter. It moves with it.</param>
    public static Canvas Pale(Color paper, Color ink, bool dark, Transform? rise = null, UIElement? letter = null)
    {
        Brush Of(double light, double night) => Frozen(new SolidColorBrush(Handwriting.Mix(paper, ink, dark ? night : light)));
        return Sheet(rise, letter, (Back, Of(.20, .09)), (Letter, Of(.05, .25)), (Front, Of(.135, .14)), (First, Of(.11, .175)), (Second, Of(.085, .21)), (Third, Of(.06, .245)));
    }
    public static Canvas Lit(Transform? rise = null, UIElement? letter = null) =>
        Sheet(rise, letter, (Back, Slope(.2, ("#4A6CEB", 0), ("#2B49C8", 1))), (Letter, Slope(.15, ("#FFFFFF", 0), ("#DCEAFF", 1))),
            (Front, Slope(.22, ("#66BDFF", 0), ("#2E83F5", .5), ("#1D58DB", 1))), (First, Plain("#85BEFF")), (Second, Plain("#A9D1FF")), (Third, Plain("#D2E8FF")));
    /// <summary>Lays the colours over the greys behind a soft edge. At -20 there are none yet, and at 420 nothing else is left. The greys go where the colours are complete, so none of them shows around the shapes.</summary>
    public static TranslateTransform Reveal(Canvas pale, Canvas lit)
    {
        var way = new TranslateTransform(420, 0); static Color Clear(byte a) => Color.FromArgb(a, 0, 0, 0);
        LinearGradientBrush Edge(params (byte Alpha, double At)[] stops) => new() { MappingMode = BrushMappingMode.Absolute, StartPoint = new(-150, 0), EndPoint = new(0, 32), Transform = way, GradientStops = [.. stops.Select(s => new GradientStop(Clear(s.Alpha), s.At))] };
        lit.OpacityMask = Edge((255, 0), (255, .3), (0, 1)); pale.OpacityMask = Edge((0, 0), (0, .12), (255, .3)); return way;
    }


    static Canvas Sheet(Transform? rise, UIElement? letter, params (string Shape, Brush Fill)[] parts)
    {
        var sheet = new Apart { Width = 256, Height = 256, IsHitTestVisible = false };
        foreach (var p in parts)
        {
            var part = new Path { Data = Geometry.Parse(p.Shape), Fill = p.Fill };
            if (p.Shape != Letter) { sheet.Children.Add(part); continue; }
            // It is long enough to be behind the front when it has risen, and never comes out below.
            var slot = new Canvas { Clip = new RectangleGeometry(new(-10, -200, 276, 432)) }; var paper = new Canvas(); if (rise != null) paper.RenderTransform = rise;
            sheet.Children.Add(slot); slot.Children.Add(paper); paper.Children.Add(part); if (letter != null) paper.Children.Add(letter);
        }
        return sheet;
    }
    static Brush Plain(string colour) => Frozen(new SolidColorBrush(ColorOf(colour).Color));
    static Brush Slope(double lean, params (string Colour, double At)[] stops) { var b = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(lean, 1) }; foreach (var s in stops) b.GradientStops.Add(new(ColorOf(s.Colour).Color, s.At)); return Frozen(b); }
    static Brush Frozen(Brush b) { b.Freeze(); return b; }
}

/// <summary>The fine upright lines of laid paper, with a light that can go over them.</summary>
sealed class Laid : FrameworkElement
{
    readonly Brush light; readonly TranslateTransform along = new(-520, 0);
    public Laid(Color ink, bool dark)
    {
        Color Of(double part) => Color.FromArgb((byte)(255 * part), ink.R, ink.G, ink.B); double faint = dark ? .055 : .05, bright = dark ? .19 : .17;
        light = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new(0, 0), EndPoint = new(420, 90), Transform = along, GradientStops = [new(Of(faint), 0), new(Of(bright), .5), new(Of(faint), 1)] };
        System.Windows.Media.RenderOptions.SetEdgeMode(this, EdgeMode.Aliased); IsHitTestVisible = false;
    }
    /// <summary>What moves the light.</summary>
    public TranslateTransform Way => along;
    protected override void OnRender(DrawingContext d) { for (double x = 17; x < ActualWidth; x += 34) d.DrawRectangle(light, null, new(x, 0, 1, ActualHeight)); }
}
