namespace Correspo.Shell;

/// <summary>Filled for an email that is flagged, Drawn for the command that flags, Plain where it is only offered.</summary>
public enum FlagShape { Plain, Drawn, Filled }

/// <summary>The flag: a clear red, filled where an email has one.</summary>
public sealed class FlagSign : Grid
{
    readonly TextBlock sign = Symbol(Icons.Flag, "Flag"); FlagShape? shape;
    public FlagSign(FlagShape shape, double size)
    {
        sign.FontSize = size; VerticalAlignment = VerticalAlignment.Center; HorizontalAlignment = HorizontalAlignment.Center;
        Children.Add(sign); Shape = shape;
    }
    public FlagShape Shape
    {
        get => shape ?? FlagShape.Plain;
        set
        {
            if (shape == value) return;
            shape = value; sign.Text = value == FlagShape.Filled ? Icons.FlagFilled : Icons.Flag; sign.SetResourceReference(TextBlock.ForegroundProperty, value == FlagShape.Plain ? "Ink" : "Flag");
        }
    }
}
