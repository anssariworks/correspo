using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>Menus that every place with an editor has in common.</summary>
static class TextMenus
{
    /// <summary>Behind cells of a table. Light ones first, because a table is there to be read.</summary>
    static readonly (string Colour, string Name)[] shades = [("", "No shading"), ("#F2F2F2", "Light grey"), ("#DEEBF7", "Light blue"), ("#DDF1F0", "Light teal"), ("#E2F0D9", "Light green"), ("#FFF6CC", "Light yellow"), ("#FCE5D4", "Light orange"), ("#FADBDB", "Light red"), ("#E9E0F3", "Light purple"),
        ("#BFBFBF", "Grey"), ("#9DC3E6", "Blue"), ("#A9D18E", "Green"), ("#FFE083", "Yellow"), ("#595959", "Dark grey"), ("#1F5FA8", "Dark blue"), ("#3F7D2A", "Dark green")];

    /// <summary>What can be done with the table the caret stands in.</summary>
    public static IEnumerable<Control> Table(EditorState now, Action<EditorCommand, string?> run, FrameWindow window)
    {
        MenuItem Under(string name, params Control[] items) { var m = new MenuItem { Header = name }; foreach (var i in items) m.Items.Add(i); return m; }
        MenuItem Do(string name, EditorCommand command) => Option(name, () => run(command, null)).Id("Table." + command);
        yield return Under("Insert", Do("Row above", EditorCommand.AddRowAbove), Do("Row below", EditorCommand.AddRowBelow), Do("Column before", EditorCommand.AddColumnBefore), Do("Column after", EditorCommand.AddColumnAfter));
        yield return Under("Delete", Do("Row", EditorCommand.DeleteRow), Do("Column", EditorCommand.DeleteColumn), Do("Table", EditorCommand.DeleteTable));
        yield return Under("Select", Do("Row", EditorCommand.SelectRow), Do("Column", EditorCommand.SelectColumn), Do("Table", EditorCommand.SelectTable));
        yield return new Separator();
        var shade = Under("Cell shading", [.. shades.Select(s => Option(s.Name, () => run(EditorCommand.CellShade, s.Colour), check: now.Shade == s.Colour, icon: Tint(s.Colour))), new Separator(),
            Option("More colours…", () => { if (Palette.Pick(window, Colors.White) is { } c) run(EditorCommand.CellShade, c); })]); shade.Id("Table.Shade");
        yield return shade;
        if (now.Cells > 1) yield return Do("Merge cells", EditorCommand.MergeCells);
        if (now.Merged) yield return Do("Split cell", EditorCommand.SplitCell);
        yield return Do("Equal column widths", EditorCommand.EvenColumns);
    }
    static Border Tint(string colour) => new() { Width = 14, Height = 14, CornerRadius = new(3.5), BorderThickness = new(1), BorderBrush = Res("Line"), Background = colour.Length == 0 ? Brushes.Transparent : ColorOf(colour) };

    /// <summary>Only what every mail program draws the same way. Word's other bullets are letters of a font the reader may not have.</summary>
    public static IEnumerable<Control> Bullets(EditorState now, Action<EditorCommand, string?> run) => new[] { ("disc", "•", "Round"), ("circle", "◦", "Hollow"), ("square", "▪", "Square") }
        .Select(b => Option(b.Item3, () => run(EditorCommand.Bullets, b.Item1), check: now.Bullets && now.BulletStyle == b.Item1, icon: Sign(b.Item2, 18)).Id("Bullet." + b.Item1));
    public static IEnumerable<Control> Numbers(EditorState now, Action<EditorCommand, string?> run) => new[] { ("decimal", "1.", "1, 2, 3"), ("lower-alpha", "a.", "a, b, c"), ("upper-alpha", "A.", "A, B, C"), ("lower-roman", "i.", "i, ii, iii"), ("upper-roman", "I.", "I, II, III"), ("arabic-indic", "١.", "١، ٢، ٣") }
        .Select(b => Option(b.Item3, () => run(EditorCommand.Numbering, b.Item1), check: now.Numbering && now.BulletStyle == b.Item1, icon: Sign(b.Item2, 13)).Id("Number." + b.Item1));
    static TextBlock Sign(string text, double size) { var t = LabelText(text, "Ink", size); t.HorizontalAlignment = HorizontalAlignment.Center; t.LineHeight = 16; t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; return t; }
}
