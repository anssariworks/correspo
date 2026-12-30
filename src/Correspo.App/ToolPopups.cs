using System.Windows.Controls.Primitives;
using static Correspo.Shell.ToolSigns;

namespace Correspo.Shell;

/// <summary>The two small sheets that open at a writing tool: colours to choose from, and the grid that asks how large a table is to be. The keyboard stays in the text while one is open.</summary>
sealed class ToolPopups(FrameWindow window)
{
    /// <summary>The one opened last. Escape closes it, and only the draft hears that key.</summary>
    internal Popup? Last => palette;
    Popup? palette;
    internal void Swatches(Button at, (string Colour, string Name)[] colours, Action<string> set)
    {
        var grid = new UniformGrid { Columns = 5, Margin = new(Space.X2) };
        var popup = palette = new Popup { PlacementTarget = at, StaysOpen = false, AllowsTransparency = true, VerticalOffset = Space.X1 };
        foreach (var (colour, name) in colours)
        {
            bool none = colour == "transparent"; var dot = Dot(colour, 20); if (none) { var x = Symbol(Icons.Close, "Sub", 9); x.HorizontalAlignment = HorizontalAlignment.Center; dot.Child = x; }
            var cell = Btn(name, dot, () => { popup.IsOpen = false; set(colour); }); cell.Padding = new(Space.X1); grid.Children.Add(cell);
        }
        var custom = Btn("More colours…", LabelText("More colours…", "Ink", Type.Secondary), () => { popup.IsOpen = false; if (Palette.Pick(window, Colors.Black) is { } c) set(c); }); custom.Margin = new(Space.X2, 0, Space.X2, Space.X2);
        var stack = new StackPanel(); stack.Children.Add(grid); stack.Children.Add(custom);
        var frame = new Border { Child = stack, BorderThickness = new(1) }.Tint("Menu"); frame.SetResourceReference(Border.BorderBrushProperty, "MenuEdge"); frame.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        popup.Child = frame; popup.IsOpen = true;
    }
    internal void TableGrid(FrameworkElement at, Action<string> insert)
    {
        const int columns = 8, rows = 6; var grid = new UniformGrid { Columns = columns, Rows = rows, Margin = new(Space.X2, Space.X2, Space.X2, Space.X1) }; var label = LabelText("Insert table", "Sub", Type.Caption); label.Margin = new(Space.X3, 0, Space.X3, Space.X2);
        var popup = palette = new Popup { PlacementTarget = at, StaysOpen = false, AllowsTransparency = true, VerticalOffset = Space.X1 };
        for (int r = 0; r < rows; r++) for (int c = 0; c < columns; c++)
            {
                int rr = r + 1, cc = c + 1;
                var cell = new Border { Width = 20, Height = 20, Margin = new(1.5), CornerRadius = new(3), BorderThickness = new(1), BorderBrush = Res("Line") }.Tint("Field").Named($"{cc} by {rr} table");
                cell.MouseEnter += (_, _) => { label.Text = $"{cc} × {rr} table"; for (int i = 0; i < grid.Children.Count; i++) { bool on = i / columns < rr && i % columns < cc; ((Border)grid.Children[i]).Tint(on ? "Pick" : "Field").SetResourceReference(Border.BorderBrushProperty, on ? "AccentMark" : "Line"); } };
                cell.MouseLeftButtonUp += (_, _) => { popup.IsOpen = false; insert($"{rr}x{cc}"); };
                grid.Children.Add(cell);
            }
        var stack = new StackPanel(); stack.Children.Add(grid); stack.Children.Add(label);
        var frame = new Border { Child = stack, BorderThickness = new(1) }.Tint("Menu"); frame.SetResourceReference(Border.BorderBrushProperty, "MenuEdge"); frame.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        popup.Child = frame; popup.IsOpen = true;
    }
}
