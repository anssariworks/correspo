using System.Windows.Automation;
using System.Windows.Controls.Primitives;

namespace Correspo.Shell;

/// <summary>
/// Several words or phrases in one field, each a chip like the people of an email. Enter or a comma ends a word, and what is still being typed counts as well, so nothing is lost by not ending it.
/// </summary>
sealed class WordsBox : Border
{
    readonly NamePanel panel = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock hint = LabelText("", "Sub", Type.Body); readonly string first;
    readonly List<string> words = [];
    IReadOnlyList<string> told; bool taking;
    static readonly char[] ends = [',', ';', '،', '؛', '\n', '\r'];
    /// <summary>The words changed, however they are divided between chips and text.</summary>
    public event Action? Changed;
    internal TextBox Input { get; } = new() { MinWidth = 32, MinHeight = 26, VerticalContentAlignment = VerticalAlignment.Center };
    public IReadOnlyList<string> Words => [.. words.Concat(Split(Input.Text)).Distinct()];

    /// <param name="hint">Shown while the field is empty.</param>
    public WordsBox(IEnumerable<string> start, string hint)
    {
        first = hint; words.AddRange(start);
        Input.Bare(); Input.FontSize = Type.Body; Input.BorderThickness = new(0); Input.SetResourceReference(Control.ForegroundProperty, "Ink"); Input.SetResourceReference(TextBoxBase.CaretBrushProperty, "Ink");
        AutomationProperties.SetHelpText(Input, first + ". Press Enter or type a comma to add another. Any one of them is enough.");
        // The text of a bare box starts two pixels in. The hint lies exactly on it.
        this.hint.IsHitTestVisible = false; this.hint.Margin = new(2, 0, 0, 0); this.hint.VerticalAlignment = VerticalAlignment.Center;
        var writing = new Grid { Margin = new(0, 2, 0, 2) }; writing.Children.Add(this.hint); writing.Children.Add(Input); panel.Children.Add(writing);
        Child = panel; FieldFrame.Dress(this); Cursor = Cursors.IBeam;
        MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is not TextBox) { Input.Focus(); Input.CaretIndex = Input.Text.Length; e.Handled = true; } };
        Input.TextChanged += (_, _) =>
        {
            if (taking) return;
            Input.FlowDirection = Direction.IsRightToLeft(Input.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            if (Ended(Input.Text)) Take(); Hint(); Tell();
        };
        OneLine.Paste(Input, "; ", columns: true);
        Input.LostKeyboardFocus += (_, _) => Take();
        Input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Input.Text.Trim().Length > 0) { e.Handled = true; Take(); }
            else if (e.Key is Key.Back or Key.Left && Input.CaretIndex == 0 && Input.SelectionLength == 0 && words.Count > 0) { e.Handled = true; Chip(words.Count - 1).Focus(); }
        };
        Draw(); told = Words;
    }
    /// <summary>A comma inside quotation marks belongs to the phrase.</summary>
    static bool Ended(string text) { bool quoted = false; foreach (char c in text) if (c == '"') quoted = !quoted; else if (!quoted && ends.Contains(c)) return true; return false; }
    static IEnumerable<string> Split(string text)
    {
        var word = new System.Text.StringBuilder(); bool quoted = false; int marks = text.Count(c => c == '"');
        foreach (char c in text + ends[0])
        {
            // A single mark, as in 5", is a character like any other.
            if (c == '"' && marks > 1) { quoted = !quoted; continue; }
            if (quoted || !ends.Contains(c)) { word.Append(c); continue; }
            if (word.ToString().Trim() is { Length: > 0 } one) yield return one;
            word.Clear();
        }
        if (word.ToString().Trim() is { Length: > 0 } rest) yield return rest;
    }
    void Take()
    {
        var next = Split(Input.Text).ToList(); if (next.Count == 0 && Input.Text.Length == 0) return;
        taking = true; Input.Text = ""; Input.FlowDirection = FlowDirection.LeftToRight; taking = false;
        foreach (var w in next) if (!words.Contains(w, StringComparer.CurrentCultureIgnoreCase)) words.Add(w);
        Draw(); Tell();
    }
    void Tell() { var now = Words; if (now.SequenceEqual(told)) return; told = now; Changed?.Invoke(); }
    /// <summary>After the first word the hint says how the others count.</summary>
    void Hint() { hint.Text = words.Count == 0 ? first : "or…"; hint.Show(Input.Text.Length == 0); }
    Button Chip(int at) => (Button)panel.Children[at];
    void Draw()
    {
        while (panel.Children.Count > 1) panel.Children.RemoveAt(0);
        for (int i = 0; i < words.Count; i++) panel.Children.Insert(i, Face(words[i]));
        Hint();
    }
    void Remove(string word, bool edit)
    {
        int at = words.IndexOf(word); if (at < 0) return;
        if (edit) Take();
        words.Remove(word); Draw(); if (edit) { Input.Text = word.IndexOfAny(ends) >= 0 ? $"\"{word}\"" : word; Input.SelectAll(); }
        Tell(); Input.Focus();
    }
    Button Face(string word)
    {
        var name = LabelText("", "Ink", Type.Secondary); name.Bidi(word); name.MaxWidth = 280;
        var x = Btn("Remove " + word, Symbol(Icons.Close, "Sub", 9), () => Remove(word, false)).Id("Word.Remove"); x.Padding = new(6, 5, 6, 5); x.Margin = new(4, 0, -5, 0); x.Focusable = false;
        var face = new DockPanel(); face.DockIn(x, Dock.Right); face.DockIn(name);
        var chip = Btn(word, face, () => { }).Id("Word"); chip.Tint("Field"); chip.Padding = new(9, 1, 6, 1); chip.Margin = new(0, 2, 5, 2); chip.MinHeight = 26; chip.Cursor = Cursors.Arrow; chip.IsTabStop = false;
        chip.MouseDoubleClick += (_, e) => { e.Handled = true; Remove(word, true); };
        chip.PreviewKeyDown += (_, e) =>
        {
            int at = words.IndexOf(word);
            switch (e.Key)
            {
                case Key.Delete or Key.Back: Remove(word, false); break;
                case Key.Enter or Key.F2: Remove(word, true); break;
                case Key.Left: if (at > 0) Chip(at - 1).Focus(); break;
                case Key.Right: if (at < words.Count - 1) Chip(at + 1).Focus(); else { Input.Focus(); Input.CaretIndex = 0; } break;
                default: return;
            }
            e.Handled = true;
        };
        return chip;
    }
}

/// <summary>Gives a field that holds chips the look of the text fields around it.</summary>
static class FieldFrame
{
    public static T Dress<T>(T frame) where T : Border
    {
        frame.BorderThickness = new(1); frame.Padding = new(Space.X2 - 2, 1, Space.X1, 1); frame.MinHeight = Metric.Field; frame.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        void Edge() => frame.SetResourceReference(Border.BorderBrushProperty, frame.IsKeyboardFocusWithin ? "AccentMark" : "Line");
        frame.IsKeyboardFocusWithinChanged += (_, _) => Edge(); Edge(); return frame.Tint("Paper");
    }
}
