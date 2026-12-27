using System.Globalization;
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
        MenuItem Under(string name, params Control[] items) { var m = new MenuItem { Header = name }.Signed(); foreach (var i in items) m.Items.Add(i); return m; }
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

    /// <summary>The first three look the same in every mail program. The others do in most, and the rest show a round bullet instead.</summary>
    public static IEnumerable<Control> Bullets(EditorState now, Action<EditorCommand, string?> run, FrameWindow window) => new[] { ("disc", "•", "Round"), ("circle", "◦", "Hollow"), ("square", "▪", "Square"), ("dash", "–", "Dash"), ("arrow", "→", "Arrow"), ("tick", "✓", "Tick") }
        .Select(b => (Control)Option(b.Item3, () => run(EditorCommand.Bullets, b.Item1), check: now.Bullets && now.BulletStyle == b.Item1, icon: Sign(b.Item2, b.Item1 is "disc" or "circle" or "square" ? 18 : 13)).Id("Bullet." + b.Item1)).Concat(now.Bullets ? [new Separator(), .. Beginnings(0, false, run, window)] : []);
    /// <summary>The kinds of numbers, and in a numbered list where they begin. A program that doesn't know the brackets shows the same numbers with a full stop.</summary>
    public static IEnumerable<Control> Numbers(EditorState now, Action<EditorCommand, string?> run, FrameWindow window) => new[] { ("decimal", "1.", "1.  2.  3."), ("decimal)", "1)", "1)  2)  3)"), ("(decimal)", "(1)", "(1)  (2)  (3)"), ("lower-alpha", "a.", "a.  b.  c."), ("lower-alpha)", "a)", "a)  b)  c)"), ("(lower-alpha)", "(a)", "(a)  (b)  (c)"),
            ("upper-alpha", "A.", "A.  B.  C."), ("lower-roman", "i.", "i.  ii.  iii."), ("(lower-roman)", "(i)", "(i)  (ii)  (iii)"), ("upper-roman", "I.", "I.  II.  III."), ("arabic-indic", "١.", "١.  ٢.  ٣.") }
        .Select(b => (Control)Option(b.Item3, () => run(EditorCommand.Numbering, b.Item1), check: now.Numbering && now.BulletStyle == b.Item1, icon: Sign(b.Item2, 13)).Id("Number." + b.Item1)).Concat(now.Number > 0 ? [new Separator(), .. Beginnings(now.Number, now.ListAbove, run, window)] : []);
    /// <summary>Where a list begins. The same under the buttons of the lists and under the right mouse button.</summary>
    /// <param name="number">The number of the item now, or 0 for a bullet.</param>
    public static IEnumerable<Control> Beginnings(int number, bool above, Action<EditorCommand, string?> run, FrameWindow window)
    {
        if (number > 0) yield return Option("Restart at 1", () => run(EditorCommand.RestartList, null), icon: Sign("1", 13)).Id("List.Restart");
        if (above) yield return Option("Continue the list above", () => run(EditorCommand.ContinueList, null), icon: Symbol(Icons.SortUp)).Id("List.Continue");
        yield return Option("Start a separate list", () => run(EditorCommand.SeparateList, null), icon: Symbol(Icons.Bullets)).Id("List.Separate");
        if (number > 0) yield return Option("Set the number…", () =>
        {
            var given = Dialog.Prompt(window, "Set the number", "Number of this item. The ones below it go on from there.", number.ToString(CultureInfo.InvariantCulture), "Set", t => int.TryParse(t.Trim(), out int n) && n is >= 1 and <= 9999 ? null : "Enter a number from 1 to 9999.");
            if (given != null) run(EditorCommand.SetNumber, int.Parse(given.Trim(), CultureInfo.CurrentCulture).ToString(CultureInfo.InvariantCulture));
        }, icon: Sign("#", 13)).Id("List.Number");
    }
    static TextBlock Sign(string text, double size) { var t = LabelText(text, "Ink", size); t.HorizontalAlignment = HorizontalAlignment.Center; t.LineHeight = 16; t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; return t; }
}
