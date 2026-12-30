namespace Correspo.Shell;

/// <summary>The pictures of the writing tools that no icon font has: letters that show what a tool does to them, the pens, and icons drawn on their own square. Every place with an editor takes them from here.</summary>
static class ToolSigns
{
    /// <summary>One letter is a letter of the app's own font. The sign for a text colour in the icon font has a line of its own under the A.</summary>
    internal const string InkSign = "A";
    /// <summary>The tip of a highlighter, as tall and as wide as the A beside it and on the same two lines. The one in the icon font is half as tall again.</summary>
    const string Tip = "M4,3.85 V6.75 L5.9,9.35 V13.35 L10.1,11.35 V9.35 L12,6.75 V3.85 M4,6.75 H12 M5.9,9.35 H10.1";
    internal static Grid PenFace(string glyph, Border bar)
    {
        // The sign stands on the same line as its neighbours, and the colour hangs under it.
        FrameworkElement mark = glyph == InkSign ? LabelText(glyph, "Ink", 15) : glyph == Icons.Highlight ? Drawn(Tip) : Symbol(glyph); mark.VerticalAlignment = VerticalAlignment.Center; mark.HorizontalAlignment = HorizontalAlignment.Center;
        var face = new Grid { Width = Metric.Glyph, Height = 26 }; face.Children.Add(mark); face.Children.Add(bar); return face;
    }
    internal static Border PenBar() => new() { Height = 3, Width = 14, CornerRadius = new(1.5), VerticalAlignment = VerticalAlignment.Bottom, SnapsToDevicePixels = true };
    internal static Border Dot(string colour, double size) => new() { Width = size, Height = size, CornerRadius = new(size / 4), BorderThickness = new(1), BorderBrush = Res("Line"), Background = colour == "transparent" ? Brushes.Transparent : ColorOf(colour) };
    /// <summary>A tool shown by the letters it works on, with a small one below or above the line where the tool puts it.</summary>
    internal static FrameworkElement Letters(string text, double size, string? small = null, bool raised = false)
    {
        var word = LabelText(text, "Ink", size, small == null); word.VerticalAlignment = VerticalAlignment.Center; if (small == null) return word;
        var mark = LabelText(small, "Ink", 9, true); mark.VerticalAlignment = raised ? VerticalAlignment.Top : VerticalAlignment.Bottom; mark.Margin = new(1, 0, 0, 0);
        var line = Line(word, mark); line.Height = 20; line.VerticalAlignment = VerticalAlignment.Center; return line;
    }
    /// <summary>A letter and the pen that dresses it.</summary>
    internal static FrameworkElement StyleIcon()
    {
        var g = new Grid { Width = Metric.Glyph + 2, Height = Metric.Glyph + 2, VerticalAlignment = VerticalAlignment.Center };
        var letter = LabelText("A", "Ink", 14); letter.HorizontalAlignment = HorizontalAlignment.Left; letter.VerticalAlignment = VerticalAlignment.Center; letter.Margin = new(0, -2, 0, 0);
        var pen = Symbol(Icons.Painter, "Accent", 10); pen.HorizontalAlignment = HorizontalAlignment.Right; pen.VerticalAlignment = VerticalAlignment.Bottom;
        g.Children.Add(letter); g.Children.Add(pen); return g;
    }
    internal static FrameworkElement ListIcon()
    {
        // The three lines of the sign for bullets, with numbers before them. A canvas doesn't cut off what is a little taller than its line.
        var g = new Canvas { Width = Metric.Glyph, Height = Metric.Glyph, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++)
        {
            double y = 3 + 5 * i; var n = LabelText((i + 1).ToString(), "Ink", 6, true); n.Measure(new(20, 20)); Canvas.SetTop(n, y - n.DesiredSize.Height / 2); g.Children.Add(n);
            var l = new Border { Height = 1.2, Width = 10 }.Tint("Ink"); Canvas.SetLeft(l, 6); Canvas.SetTop(l, y - 0.6); g.Children.Add(l);
        }
        return g;
    }
    /// <summary>The picture of a paragraph's direction, the same wherever a text can be given one.</summary>
    internal static FrameworkElement DirectionIcon(bool rightToLeft) => rightToLeft
        ? Drawn("M5.5,2.5 V13.5 M8,2.5 V13.5 M9,2.5 H4.4 C2.6,2.5 1.4,3.7 1.4,5.3 C1.4,6.9 2.6,8.1 4.4,8.1 H5.5", "M14.5,5.2 L11,8 L14.5,10.8 Z")
        : Drawn("M10.5,2.5 V13.5 M13,2.5 V13.5 M14,2.5 H9.4 C7.6,2.5 6.4,3.7 6.4,5.3 C6.4,6.9 7.6,8.1 9.4,8.1 H10.5", "M1.5,5.2 L5,8 L1.5,10.8 Z");
    /// <summary>An icon the font has no glyph for, drawn on its 16 px square: thin strokes, and one solid shape for an arrowhead.</summary>
    internal static FrameworkElement Drawn(string strokes, string? solid = null)
    {
        var canvas = new Canvas { Width = 16, Height = 16 };
        var line = new System.Windows.Shapes.Path { Data = Geometry.Parse(strokes), StrokeThickness = 1.1, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        line.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Ink"); canvas.Children.Add(line);
        if (solid != null) { var shape = new System.Windows.Shapes.Path { Data = Geometry.Parse(solid) }; shape.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Ink"); canvas.Children.Add(shape); }
        return new Viewbox { Width = Metric.Glyph, Height = Metric.Glyph, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
    }
}
