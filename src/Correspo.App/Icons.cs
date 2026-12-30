using System.Windows.Shapes;
using IOPath = System.IO.Path;

namespace Correspo.Shell;

/// <summary>Glyphs of Windows' icon font, named by what they show. Each was looked at on a rendered sheet of the font, and a check makes sure none is an empty box.</summary>
public static class Icons
{
    public const string Clock = "\uE823", Search = "\uE721", Filter = "\uE71C", Sort = "\uE8CB", SortUp = "\uE74A", SortDown = "\uE74B", Sun = "\uE706", Moon = "\uE708",
        Lock = "\uE72E", Folder = "\uE8B7", FolderOpen = "\uE838", Flag = "\uE7C1", FlagFilled = "\uEB4B", Tick = "\uE73E", Add = "\uE710", Close = "\uE711", More = "\uE712", Mail = "\uE715",
        ChevronDown = "\uE70D", ChevronUp = "\uE70E", ChevronLeft = "\uE76B", ChevronRight = "\uE76C", Back = "\uE72B", Forward = "\uE72A";
    public const string Menu = "\uE700", Sync = "\uE72C", Settings = "\uE713", Archive = "\uE7B8", MoveTo = "\uE8DE", Read = "\uE8C3", Tag = "\uE8EC", Undo = "\uE7A7", Sent = "\uE724";
    public const string Link = "\uE71B", Signature = "\uEDC6", OpenWindow = "\uE8A7", Table = "\uE80A", Picture = "\uE91B", Bold = "\uE8DD", Italic = "\uE8DB", Underline = "\uE8DC", Highlight = "\uE7E6", FontGrow = "\uE8E8", FontShrink = "\uE8E7", Bullets = "\uE8FD", Eraser = "\uE75C", AlignLeft = "\uE8E4", AlignCentre = "\uE8E3", AlignRight = "\uE8E2";
    public const string Calendar = "\uE787", Edit = "\uE70F", Copy = "\uE8C8", Delete = "\uE74D", Play = "\uE768", Video = "\uE714", Repeat = "\uE8EE", Globe = "\uE909", Warning = "\uE7BA", Bell = "\uEA8F", Person = "\uE716", AddPerson = "\uE8FA";
    public const string Shrink = "\uE73F", Attach = "\uE723", Important = "\uE8C9", Paste = "\uE77F", Cut = "\uE8C6", Redo = "\uE7A6", Strike = "\uEDE0", Quote = "\uE9B1", Painter = "\uE771";
    public const string Save = "\uE74E", Print = "\uE749", Info = "\uE946", Day = "\uE8BF", ToToday = "\uE8D1", Week = "\uE8C0", Pin = "\uE718", Unpin = "\uE77A", NewFolder = "\uE8F4", Rename = "\uE8AC", Hide = "\uED1A", Eye = "\uE890", Question = "\uE897", Page = "\uE7C3", All = "\uE8B3", Zoom = "\uE71E", Book = "\uE82D", Away = "\uE8F2";
    /// <summary>Mail folders with a meaning of their own. The inbox is the closed envelope beside Unread's open one, junk the sign for "no", and the outbox an envelope on its way out.</summary>
    public const string Inbox = Mail, Junk = "\uE733", Outbox = "\uE89C";
}

/// <summary>Reply, Reply All and Forward drawn as Outlook draws them. Reply All is always the purple double arrow.</summary>
public static class MailIcons
{
    const string reply = "M8.2,3.6 L3,8.8 L8.2,14 M3.4,8.8 H11 C14.6,8.8 17,11.2 17,14.8 V16.4";
    const string replyAll = "M6.6,3.6 L1.4,8.8 L6.6,14 M11.4,3.6 L6.2,8.8 L11.4,14 M6.6,8.8 H13 C16.4,8.8 18.6,11.2 18.6,14.8 V16.4";
    const string forward = "M11.8,3.6 L17,8.8 L11.8,14 M16.6,8.8 H9 C5.4,8.8 3,11.2 3,14.8 V16.4";
    static System.Windows.Shapes.Path Stroke(string data, string brush, double thickness)
    {
        var path = new System.Windows.Shapes.Path { Data = Geometry.Parse(data), StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        path.SetResourceReference(Shape.StrokeProperty, brush);
        return path;
    }
    static Viewbox Draw(string data, string brush, double size) => Sized(size, Stroke(data, brush, 1.7));
    static Viewbox Sized(double size, params UIElement[] parts)
    {
        var canvas = new Canvas { Width = 20, Height = 20 };
        foreach (var p in parts) canvas.Children.Add(p);
        return new Viewbox { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, Child = canvas };
    }
    static readonly Lazy<Geometry> newMail = new(() => WithPlus(Icons.Mail, 11.5)), newEvent = new(() => WithPlus(Icons.Calendar, 12)), people = new(WithPerson);
    // The font has no signs of its own for these. The sign itself is the font's, so its lines are as thin as those beside it and it stands on the same height. What is added is solid and stands at its lower right, as the arrow does on the folder of Move.
    static Geometry Sign(string sign) => new FormattedText(sign, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Type.Icons, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), Metric.Glyph, Brushes.Black, 1).BuildGeometry(new());
    static Geometry Join(Geometry a, Geometry b, GeometryCombineMode how) => Geometry.Combine(a, b, how, null, .001, ToleranceType.Absolute);
    static Geometry With(string sign, Geometry room, Geometry added) { var whole = Join(Join(Sign(sign), room, GeometryCombineMode.Exclude), added, GeometryCombineMode.Union); whole.Freeze(); return whole; }
    static Geometry WithPlus(string sign, double y)
    {
        const double x = 12, circle = 4, air = 1, arm = 2.2, line = 1;
        var plus = Join(new RectangleGeometry(new(x - arm, y - line / 2, arm * 2, line)), new RectangleGeometry(new(x - line / 2, y - arm, line, arm * 2)), GeometryCombineMode.Union);
        return With(sign, new EllipseGeometry(new(x, y), circle + air, circle + air), Join(new EllipseGeometry(new(x, y), circle, circle), plus, GeometryCombineMode.Exclude));
    }
    /// <summary>A solid person beside the three lines of the next button, on their heights: one opens the accounts, the other the sidebar (owner, 29 December 2026).</summary>
    static Geometry WithPerson()
    {
        const double from = 9.2, line = 1; var lines = Sign(Icons.Menu).Bounds; double half = line / 2;
        string rows = string.Join(' ', new[] { lines.Top + half, (lines.Top + lines.Bottom) / 2, lines.Bottom - half }.Select(y => FormattableString.Invariant($"M{from + half},{y} H{lines.Right - half}")));
        var drawn = Geometry.Parse(rows).GetWidenedPathGeometry(new Pen(Brushes.Black, line) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, .001, ToleranceType.Absolute);
        var person = Join(new EllipseGeometry(new(3.7, 5), 2.4, 2.4), Geometry.Parse("M0,13.4 V12.6 C0,10 1.4,8.5 3.7,8.5 S7.4,10 7.4,12.6 V13.4 Z"), GeometryCombineMode.Union);
        var whole = Join(person, drawn, GeometryCombineMode.Union); whole.Freeze(); return whole;
    }
    static FrameworkElement Filled(Geometry shape, double size, string brush)
    {
        var path = new System.Windows.Shapes.Path { Data = shape }; path.SetResourceReference(Shape.FillProperty, brush);
        var canvas = new Canvas { Width = Metric.Glyph, Height = Metric.Glyph }; canvas.Children.Add(path);
        return new Viewbox { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, Child = canvas };
    }
    public static FrameworkElement NewMail(double size = Metric.Glyph, string brush = "Ink") => Filled(newMail.Value, size, brush);
    public static FrameworkElement NewEvent(double size = Metric.Glyph, string brush = "Ink") => Filled(newEvent.Value, size, brush);
    public static FrameworkElement Accounts(double size = Metric.Glyph, string brush = "Ink") => Filled(people.Value, size, brush);
    /// <summary>A window with tabs in it.</summary>
    public static FrameworkElement Tab(double size = 16, string brush = "Ink") => Sized(size, Stroke("M4.7,3.5 H15.3 C16.5,3.5 17.5,4.5 17.5,5.7 V14.3 C17.5,15.5 16.5,16.5 15.3,16.5 H4.7 C3.5,16.5 2.5,15.5 2.5,14.3 V5.7 C2.5,4.5 3.5,3.5 4.7,3.5 Z M10,3.5 V8 M10,8 H17.5", brush, 1.4));
    public static FrameworkElement Reply(double size = 18) => Draw(reply, "ReplyPurple", size);
    public static FrameworkElement ReplyAll(double size = 18) => Draw(replyAll, "ReplyPurple", size);
    public static FrameworkElement Forward(double size = 18) => Draw(forward, "ForwardBlue", size);

    /// <summary>Glyph and colour for an attachment, by extension. No shell call, so it can't touch a cloud file.</summary>
    public static (string Glyph, string Color) ForFile(string name, AttachmentKind kind) => kind switch
    {
        AttachmentKind.Message => ("\uE715", "#B8860B"),
        AttachmentKind.CloudLink => ("\uE753", "#2B7CD3"),
        _ => IOPath.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf" => ("\uEA90", "#D13438"),
            ".doc" or ".docx" or ".rtf" or ".dotx" => ("\uE8A5", "#2B7CD3"),
            ".xls" or ".xlsx" or ".csv" or ".xlsm" => ("\uE9F9", "#21A366"),
            ".ppt" or ".pptx" or ".potx" => ("\uE8FD", "#D35230"),
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".tif" or ".tiff" or ".bmp" or ".svg" or ".webp" or ".psd" or ".ai" or ".indd" => ("\uEB9F", "#8661C5"),
            ".zip" or ".7z" or ".rar" => ("\uF012", "#C19C00"),
            ".ics" => ("\uE787", "#2B7CD3"),
            ".mp4" or ".mov" or ".avi" => ("\uE714", "#8661C5"),
            _ => ("\uE7C3", "#7A8794")
        }
    };
}
