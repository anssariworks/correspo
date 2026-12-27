using System.Windows;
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
/// <param name="BulletStyle">disc, circle, square, dash, arrow or tick for bullets. For numbers their CSS name, with its brackets where it has some: decimal) or (lower-alpha).</param>
/// <param name="Number">The number of the item in a numbered list, otherwise 0. <paramref name="ListAbove"/> tells whether a numbered list stands above that it could go on from.</param>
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
    string BulletStyle = "", int Number = 0, bool ListAbove = false, int Cells = 0, bool Merged = false, string Shade = "", bool Picture = false, bool Held = false);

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
    PaintFormat,
    /// <summary>The numbers begin again at 1 from this item on.</summary>
    RestartList,
    /// <summary>The same with an empty line before it, also for bullets: two lists that no longer have anything to do with each other.</summary>
    SeparateList,
    /// <summary>The numbers go on from the list above.</summary>
    ContinueList,
    /// <summary>Gives this item the number in the value.</summary>
    SetNumber
}

/// <summary>The small help while writing. Each part only looks at the word that was just finished.</summary>
/// <param name="Capitals">Sentences, the days and "I" begin with a capital.</param>
/// <param name="Mistakes">Common slips of the keyboard are put right.</param>
/// <param name="Grammar">Likely slips of grammar get a line under them.</param>
/// <param name="Foreign">The PC is also set up for another language in Latin letters, so words that could belong to it are left alone.</param>
public sealed record WritingHelp(bool Capitals, bool Mistakes, bool Grammar, bool Foreign);

/// <summary>Somebody an @ in the text can name.</summary>
public sealed record Mentioned(string Name, string Address);

/// <summary>What the menu of the right mouse button is about.</summary>
/// <param name="At">Where it was asked for, from the top left corner of the editor.</param>
/// <param name="Spelling">The browser's proposals for a misspelt word.</param>
/// <param name="Learn">Adds that word to the dictionary of the PC, or null.</param>
/// <param name="Word">The word under the pointer, and <paramref name="Before"/> the one before it. <paramref name="Slip"/> is what is marked there as a slip of grammar, and <paramref name="Put"/> what it probably should be.</param>
public sealed record EditorMenu(Point At, IReadOnlyList<(string Word, Action Take)> Spelling, Action? Learn, string Word, string Before, string Slip, string Put, bool Selected, bool Bullets, int Number, bool ListAbove, bool InTable, bool Picture)
{
    /// <summary>To be called when the menu has closed, whatever was chosen.</summary>
    public required Action Closed { get; init; }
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
public sealed record SurfaceTones(string Surface, string Ink, string Sub, string Line, string Hover, string Pick, string Accent, string Veil, string Menu, string Choice)
{
    public static SurfaceTones Current { get; set; } = new("#FFFFFF", "#1B1B1B", "#5F5F5F", "#D6D6D6", "#F0F0F0", "#E3E3E3", "#0B63B6", "rgba(27,27,27,.14)", "#EDEDED", "rgba(27,27,27,.06)");
}

public sealed record DroppedImage(string Name, string ContentType, byte[] Bytes);
