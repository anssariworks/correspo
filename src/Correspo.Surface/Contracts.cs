using System.Windows.Input;

namespace Correspo.Surface;

/// <summary>Initial content for the editor. Html is a body fragment whose inline images are cid: references.</summary>
/// <param name="ReadOnly">Shown and not written into.</param>
public sealed record EditorDocument(string Html, bool RightToLeft = false, string FontFamily = "Aptos, Calibri, Segoe UI", double FontSize = 12,
    string Background = "#FFFFFF", string Foreground = "#1B1B1B", string Language = "en", bool ReadOnly = false);

/// <summary>A file of a quoted email, shown under the header of that email.</summary>
/// <param name="Glyph">Its picture, a letter of the icon font.</param>
public sealed record QuotedFile(string Name, string Glyph, string Colour, string Tip);

/// <summary>Formatting at the caret, for the toolbar.</summary>
/// <param name="Style">normal, heading1, heading2 or heading3.</param>
/// <param name="Spacing">Lines of the paragraph as Outlook counts them: 1 is single, 0 is a measure that is none of its choices.</param>
/// <param name="Painting">The format painter holds a look and waits for the text to put it on.</param>
/// <param name="BulletStyle">The bullet or the kind of number of the list the caret is in, by its CSS name.</param>
/// <param name="Cells">How many cells of a table are chosen as cells. 0 while the caret is only in one.</param>
/// <param name="Shade">The colour behind the cell, or behind all chosen cells when they share one.</param>
/// <param name="Held">A picture, cells or a tool is held, and Escape lets go of it before it means anything else.</param>
public sealed record EditorState(bool Bold = false, bool Italic = false, bool Underline = false, bool Strike = false, bool Bullets = false,
    bool Numbering = false, string Align = "left", bool RightToLeft = false, string Font = "", double Size = 0, string Color = "",
    string Highlight = "", bool CanUndo = false, bool CanRedo = false, bool InTable = false, string? Link = null, bool HasSelection = false,
    bool Subscript = false, bool Superscript = false, string Style = "normal", bool Quote = false, double Spacing = 1, bool SpaceBefore = false, bool SpaceAfter = false, bool Painting = false,
    string BulletStyle = "", int Cells = 0, bool Merged = false, string Shade = "", bool Picture = false, bool Held = false);

public enum EditorCommand
{
    Undo, Redo, Bold, Italic, Underline, Strike, Subscript, Superscript, Font, Size, Color, Highlight, ClearFormatting,
    AlignLeft, AlignCenter, AlignRight, Justify, LeftToRight, RightToLeft, Bullets, Numbering, Indent, Outdent,
    Link, Unlink, InsertTable, AddRowBelow, AddColumnAfter, DeleteRow, DeleteColumn, DeleteTable, HorizontalRule, SelectAll,
    Cut, Copy, Paste, PasteText,
    /// <summary>The next size up or down in Word's list of sizes.</summary>
    Grow, Shrink,
    /// <summary>Puts the highlight on, or takes it off text that already has it. A value names the colour; without one the last highlight is used.</summary>
    ToggleHighlight,
    /// <summary>sentence, lower, upper, capitalize or toggle, on the selection or the word at the caret.</summary>
    ChangeCase,
    /// <summary>Lines such as 1.5, or "before" and "after" for the space around a paragraph, which switch it on and off.</summary>
    LineSpacing,
    /// <summary>normal, heading1, heading2 or heading3.</summary>
    Style,
    Quote,
    AddRowAbove, AddColumnBefore, SelectTable, SelectRow, SelectColumn, MergeCells, SplitCell, EvenColumns,
    /// <summary>The colour behind the chosen cells as #RRGGBB. Without a value it is taken away.</summary>
    CellShade,
    CropPicture,
    /// <summary>inline, left, right or center, for the selected picture.</summary>
    PlacePicture,
    /// <summary>original, or a share of it such as 50.</summary>
    SizePicture,
    /// <summary>Takes the look at the caret for the next selection. "keep" holds on to it for several, "stop" lets go.</summary>
    PaintFormat
}

/// <summary>A key chord the browser received that the application may want, such as Ctrl+Enter or Escape.</summary>
public sealed class SurfaceKeyEventArgs(Key key, ModifierKeys modifiers) : EventArgs
{
    public Key Key { get; } = key;
    public ModifierKeys Modifiers { get; } = modifiers;
    /// <summary>Set to stop the browser acting on the key as well.</summary>
    public bool Handled { get; set; }
}

/// <summary>The colours of the window, for the few tools that a page shows over a draft.</summary>
public sealed record SurfaceTones(string Surface, string Ink, string Sub, string Line, string Hover, string Pick, string Accent, string Veil)
{
    public static SurfaceTones Current { get; set; } = new("#FFFFFF", "#1B1B1B", "#5F5F5F", "#D6D6D6", "#F0F0F0", "#E3E3E3", "#0B63B6", "rgba(27,27,27,.14)");
}

public sealed record DroppedImage(string Name, string ContentType, byte[] Bytes);
