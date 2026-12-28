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
    public const string Save = "\uE74E", Print = "\uE749", Info = "\uE946", Day = "\uE8BF", ToToday = "\uE8D1", Week = "\uE8C0", Pin = "\uE718", Unpin = "\uE77A", NewFolder = "\uE8F4", Rename = "\uE8AC", Hide = "\uED1A", Eye = "\uE890", Question = "\uE9CE", Page = "\uE7C3", All = "\uE8B3", Zoom = "\uE71E", Book = "\uE82D", Away = "\uE8F2";
    /// <summary>Mail folders with a meaning of their own. The inbox is the closed envelope beside Unread's open one, junk the sign for "no", and the outbox an envelope on its way out.</summary>
    public const string Inbox = Mail, Junk = "\uE733", Outbox = "\uE89C";
}

/// <summary>Reply, Reply All and Forward drawn as Outlook draws them. Reply All is always the purple double arrow.</summary>
public static class MailIcons
{
    const string reply = "M8.2,3.6 L3,8.8 L8.2,14 M3.4,8.8 H11 C14.6,8.8 17,11.2 17,14.8 V16.4";
    const string replyAll = "M6.6,3.6 L1.4,8.8 L6.6,14 M11.4,3.6 L6.2,8.8 L11.4,14 M6.6,8.8 H13 C16.4,8.8 18.6,11.2 18.6,14.8 V16.4";
    const string forward = "M11.8,3.6 L17,8.8 L11.8,14 M16.6,8.8 H9 C5.4,8.8 3,11.2 3,14.8 V16.4";
    // The envelope leaves its top right corner to the plus, so the two never touch.
    const string envelope = "M11,4.5 H4.5 C3.4,4.5 2.5,5.4 2.5,6.5 V13.5 C2.5,14.6 3.4,15.5 4.5,15.5 H14.5 C15.6,15.5 16.5,14.6 16.5,13.5 V10.5 M2.9,6.6 L9.5,10.6 L12.2,8.9", plus = "M16,1.5 V8.5 M12.5,5 H19.5";
    const string sheet = "M10.5,4.5 H4.5 C3.4,4.5 2.5,5.4 2.5,6.5 V15.5 C2.5,16.6 3.4,17.5 4.5,17.5 H14.5 C15.6,17.5 16.5,16.6 16.5,15.5 V11 M2.5,8.5 H11 M6,2.5 V6";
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
    /// <summary>An envelope with a plus. At 20 px the plus lies on whole pixels: the icon font has no such glyph, and a small plus set beside the mail glyph would blur.</summary>
    public static FrameworkElement NewMail(double size = 20, string brush = "Ink")
    {
        var cross = Stroke(plus, brush, 2); cross.StrokeStartLineCap = cross.StrokeEndLineCap = PenLineCap.Flat; cross.SnapsToDevicePixels = true;
        return Sized(size, Stroke(envelope, brush, 1.4), cross);
    }
    /// <summary>A window with tabs in it.</summary>
    public static FrameworkElement Tab(double size = 16, string brush = "Ink") => Sized(size, Stroke("M4.7,3.5 H15.3 C16.5,3.5 17.5,4.5 17.5,5.7 V14.3 C17.5,15.5 16.5,16.5 15.3,16.5 H4.7 C3.5,16.5 2.5,15.5 2.5,14.3 V5.7 C2.5,4.5 3.5,3.5 4.7,3.5 Z M10,3.5 V8 M10,8 H17.5", brush, 1.4));
    /// <summary>A sheet of the calendar with the same plus.</summary>
    public static FrameworkElement NewEvent(double size = 20, string brush = "Ink")
    {
        var cross = Stroke(plus, brush, 2); cross.StrokeStartLineCap = cross.StrokeEndLineCap = PenLineCap.Flat; cross.SnapsToDevicePixels = true;
        return Sized(size, Stroke(sheet, brush, 1.4), cross);
    }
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
