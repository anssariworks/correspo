using System.Globalization;
using System.Windows.Automation;

namespace Correspo.Shell;

/// <summary>How one of the user's accounts is shown wherever accounts stand side by side: a short name, its letter and its colour.</summary>
sealed record AccountFace(string Id, string Label, string Whole, Color Color)
{
    /// <summary>One brush for each colour, so a row that is filled while it scrolls past makes nothing new.</summary>
    public Brush Brush => brush ??= Made(Color); Brush? brush;
    static Brush Made(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    public string Letter => StringInfo.GetNextTextElement(Label).ToUpperInvariant();
    /// <summary>The user's own accounts in their order. A shared mailbox is no account of theirs: it belongs to the one it is reached through.</summary>
    public static IReadOnlyList<AccountFace> Of(IReadOnlyList<Account> accounts, Settings pref) =>
        [.. accounts.Where(a => !a.Shared).Select(a => new AccountFace(a.Id, pref.AccountNames.GetValueOrDefault(a.Id) ?? Short(a), a.Name.Equals(a.Address.Address, StringComparison.OrdinalIgnoreCase) ? a.Name : $"{a.Name}\n{a.Address.Address}", Palette.Of(CalendarBook.ColorOf(accounts, a.Id))))];
    /// <summary>A name that is short already stays. Two accounts of one person often share the person's name, so otherwise the address says which one it is.</summary>
    internal static string Short(Account a)
    {
        const int most = 10; if (a.Name.Length is > 0 and <= most && !a.Name.Contains('@') && a.Name != a.Address.Name) return a.Name;
        var parts = a.Address.Domain.Split('.'); if (parts.Length < 2) return a.Name;
        // company.co.uk and mail.company.com are both "company".
        int at = parts.Length > 2 && parts[^1].Length == 2 && parts[^2].Length <= 3 ? parts.Length - 3 : parts.Length - 2; string name = parts[at];
        return name switch { "gmail" or "googlemail" => "Gmail", "outlook" or "hotmail" or "live" or "msn" => "Outlook", "icloud" or "me" => "iCloud", "yahoo" => "Yahoo", "proton" or "protonmail" => "Proton", "aol" => "AOL", "gmx" => "GMX", _ => char.ToUpper(name[0], CultureInfo.CurrentCulture) + name[1..].Replace('-', ' ') };
    }
}

/// <summary>
/// The accounts as squares with names, left of the sidebar: everything together first, then each account, then the way to add one. Only the one that is shown has its full colour.
/// It is there from the second account on, and the button beside the menu button puts it away.
/// </summary>
sealed class AccountStrip : ScrollViewer
{
    readonly StackPanel stack = new(); readonly List<(string? Id, Button Cell, Border Square, FrameworkElement Sign, Border Badge, TextBlock Count, TextBlock Name, Color Color)> cells = [];
    IReadOnlyList<AccountFace> shown = []; string? chosen; bool dark;
    public event Action<string?>? Chosen; public event Action? Adding;
    /// <summary>The menu of one account.</summary>
    public Func<string, IEnumerable<Control>>? Menu;
    internal IReadOnlyList<Button> Cells => [.. cells.Select(c => c.Cell)];
    internal string CountOf(string? id) => cells.First(c => c.Id == id) is { Badge.Visibility: Visibility.Visible } c ? c.Count.Text : "";

    public AccountStrip()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden; HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled; Focusable = false; Content = stack; stack.Margin = new(2, Space.X2, 2, Space.X2);
        KeyboardNavigation.SetDirectionalNavigation(stack, KeyboardNavigationMode.Contained); KeyboardNavigation.SetTabNavigation(stack, KeyboardNavigationMode.Once); this.Named("Accounts").Id("Accounts");
    }
    public void Show(IReadOnlyList<AccountFace> faces, string? now)
    {
        if (!faces.SequenceEqual(shown) || dark != Palette.IsDark)
        {
            shown = faces; dark = Palette.IsDark; var counts = cells.ToDictionary(c => c.Id ?? "", c => c.Count.Text); bool held = stack.IsKeyboardFocusWithin; stack.Children.Clear(); cells.Clear();
            Add(null, "All", "Mail of all accounts together", Symbol(Icons.Mail, "Ink", 16), ColorOf(dark ? "#7C8494" : "#6A7180").Color);
            foreach (var f in faces) Add(f.Id, f.Label, f.Whole, LabelText(f.Letter, "Ink", Type.Body, true), f.Color);
            foreach (var c in cells) Count(c.Id, counts.GetValueOrDefault(c.Id ?? "") ?? "");
            var plus = Cell("Add an account", new Border { Width = Side, Height = Side, Child = Centred(Symbol(Icons.Add, "Sub", 16)) }, LabelText("Add", "Sub", Type.Caption), () => Adding?.Invoke()).Id("Account.Add"); stack.Children.Add(plus);
            if (held) (cells.FirstOrDefault(c => c.Id == now).Cell ?? cells[0].Cell).Focus();
        }
        chosen = now; Paint();
    }
    const double Side = 36;
    static FrameworkElement Centred(FrameworkElement e) { e.HorizontalAlignment = HorizontalAlignment.Center; e.VerticalAlignment = VerticalAlignment.Center; return e; }
    void Add(string? id, string label, string tip, FrameworkElement sign, Color color)
    {
        var count = LabelText("", "OnAccent", 11, true); count.HorizontalAlignment = HorizontalAlignment.Center; count.VerticalAlignment = VerticalAlignment.Center;
        // The badge stands on the corner of its square with a ring in the shade of the window around it.
        var badge = new Border { Child = count, MinWidth = 18, Height = 18, CornerRadius = new(7), Padding = new(5, 0, 5, 1), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, -7, -7, 0), Visibility = Visibility.Collapsed, IsHitTestVisible = false }.Tint("AccentFill");
        var square = new Border { Width = Side, Height = Side, CornerRadius = new(11), Child = Centred(sign) }; var both = new Grid { Width = Side, Height = Side }; both.Children.Add(square); both.Children.Add(badge);
        var name = LabelText(label, "Sub", Type.Caption); var cell = Cell(label, both, name, () => Chosen?.Invoke(id)).Id("Account." + (id ?? "All")); cell.ToolTip = tip;
        if (id != null) { cell.ContextMenu = new ContextMenu(); cell.ContextMenuOpening += (_, e) => { e.Handled = true; if (Menu?.Invoke(id) is { } items) Pop(cell, items); }; }
        stack.Children.Add(cell); cells.Add((id, cell, square, sign, badge, count, name, color));
    }
    static Button Cell(string hint, FrameworkElement square, TextBlock name, Action run)
    {
        name.TextTrimming = TextTrimming.CharacterEllipsis; name.TextAlignment = TextAlignment.Center; name.Margin = new(0, 5, 0, 0); var face = new StackPanel(); square.HorizontalAlignment = HorizontalAlignment.Center; face.Children.Add(square); face.Children.Add(name);
        var b = Btn(hint, face, run); b.Padding = new(1, Space.X2, 1, 5); b.Margin = new(0, 0, 0, 2); b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.Resources["ControlRadius"] = new CornerRadius(12); return b;
    }
    public void Count(string? id, string text)
    {
        if (cells.FirstOrDefault(c => c.Id == id) is not { Cell: { } cell } c) return;
        c.Count.Text = text; c.Badge.Show(text.Length > 0); cell.Named(text.Length > 0 ? $"{c.Name.Text}, {text} unread" : c.Name.Text);
    }
    void Paint()
    {
        foreach (var c in cells)
        {
            bool on = c.Id == chosen; if (on) c.Cell.Tint("Parent"); else c.Cell.ClearValue(BackgroundProperty); AutomationProperties.SetItemStatus(c.Cell, on ? "Shown" : "");
            c.Name.SetResourceReference(TextBlock.ForegroundProperty, on ? "Ink" : "Sub"); c.Name.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            Color ground = on ? c.Color : Handwriting.Mix(Palette.Of("Parent"), c.Color, .16), sign = on ? Palette.Ratio(c.Color, Colors.White) >= 3 ? Colors.White : Color.FromRgb(14, 20, 32) : dark ? Handwriting.Mix(c.Color, Colors.White, .45) : c.Color;
            c.Square.Background = Solid(ground); ((TextBlock)c.Sign).Foreground = Solid(sign);
        }
        static SolidColorBrush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    }
    /// <summary>A person in front of an envelope, drawn as a line like the other icons of the bar.</summary>
    public static FrameworkElement Icon()
    {
        var line = new System.Windows.Shapes.Path { Data = person, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round }; line.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Ink");
        var box = new Canvas { Width = 24, Height = 24 }; box.Children.Add(line); return new Viewbox { Width = 22, Height = 22, Child = box };
    }
    static readonly Geometry person = Frozen("M9.2 17.5H4.8A2.3 2.3 0 0 1 2.5 15.2V6.8A2.3 2.3 0 0 1 4.8 4.5H17.2A2.3 2.3 0 0 1 19.5 6.8V8M3 6.6L11 11.4L15 9M14.4 13.4A2.6 2.6 0 1 0 19.6 13.4A2.6 2.6 0 1 0 14.4 13.4M12.2 21.2C12.5 18.9 14.4 17.8 17 17.8S21.5 18.9 21.8 21.2");
    static Geometry Frozen(string data) { var g = Geometry.Parse(data); g.Freeze(); return g; }
}
