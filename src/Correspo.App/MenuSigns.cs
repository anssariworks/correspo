using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Shapes;

namespace Correspo.Shell;

/// <summary>
/// The sign before a row of a menu. It is quiet at rest and takes the accent while the row is under the pointer or reached with the arrow keys; on a red row it turns white with the words.
/// A row that carries a tick has none, because the tick is its sign.
/// </summary>
static class MenuSigns
{
    static readonly Dictionary<string, string> signs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Open in new window"] = Icons.OpenWindow, ["Open draft"] = Icons.Edit, ["Open"] = Icons.Page, ["Whole correspondence"] = Icons.Folder, ["Forward as attachment"] = Icons.Attach, ["Message all attendees"] = Icons.Mail, ["Paste text only"] = Icons.Page, ["Paste as attachment"] = Icons.Attach, ["Reply with meeting"] = Icons.Calendar,
        ["Mark as read"] = Icons.Read, ["Mark all as read"] = Icons.Read, ["Mark as unread"] = Icons.Mail, ["Follow up"] = Icons.Flag, ["Categorise"] = Icons.Tag, ["Category"] = Icons.Tag, ["New category"] = Icons.Add,
        ["Archive"] = Icons.Archive, ["Bring back"] = Icons.Undo, ["Move to"] = Icons.MoveTo, ["Copy to"] = Icons.Copy, ["Mark as junk"] = Icons.Junk, ["Not junk"] = Icons.Inbox, ["Delete"] = Icons.Delete, ["Discard draft"] = Icons.Delete,
        ["Recall this message"] = Icons.Undo, ["Resend this message"] = Icons.Sent, ["Find messages from this person"] = Icons.Search, ["To"] = Icons.Person, ["Subject contains"] = Icons.Folder, ["Message text contains"] = Icons.Page, ["Attachment name"] = Icons.Attach, ["Has attachments"] = Icons.Attach, ["Unread"] = Icons.Mail, ["Flagged"] = Icons.Flag, ["High importance"] = Icons.Important, ["Yesterday"] = Icons.Day, ["Last week"] = Icons.Week, ["Last month"] = Icons.Calendar, ["Save as"] = Icons.Save, ["Save now"] = Icons.Save, ["Print"] = Icons.Print, ["Message details"] = Icons.Info,
        ["Today"] = Icons.ToToday, ["Tomorrow"] = Icons.Day, ["This week"] = Icons.Week, ["Next week"] = Icons.Week, ["No date"] = Icons.Flag, ["Choose a date"] = Icons.Calendar, ["Go to a date"] = Icons.Calendar, ["Mark complete"] = Icons.Tick, ["Clear flag"] = Icons.Close,
        ["Send now"] = Icons.Sent, ["Change time"] = Icons.Clock, ["Choose a time"] = Icons.Clock, ["Schedule send"] = Icons.Clock, ["Cancel and edit"] = Icons.Edit, ["Edit"] = Icons.Edit,
        ["Add to Quick access"] = Icons.Pin, ["Remove from Quick access"] = Icons.Unpin, ["New folder"] = Icons.NewFolder, ["Rename"] = Icons.Rename, ["Empty "] = Icons.Delete,
        ["New event"] = Icons.Calendar, ["New all-day event"] = Icons.Day, ["New online meeting"] = Icons.Video, ["New meeting with "] = Icons.Calendar, ["Join online meeting"] = Icons.Video, ["Propose new time"] = Icons.Clock, ["Hide this calendar"] = Icons.Hide, ["Remove from this list"] = Icons.Close,
        ["Remove from calendar"] = Icons.Delete, ["Cancel meeting"] = Icons.Delete, ["Show as"] = Icons.Eye, ["Accept"] = Icons.Tick, ["Tentative"] = Icons.Question, ["Decline"] = Icons.Close, ["Working week"] = Icons.Week, ["Calendars"] = Icons.Calendar, ["Drafts ("] = Icons.Edit, ["Add a colleague's calendar"] = Icons.AddPerson,
        ["Message to "] = Icons.Mail, ["Message the "] = Icons.Mail, ["Reply to the "] = Icons.Mail,
        ["Cut"] = Icons.Cut, ["Copy"] = Icons.Copy, ["Paste"] = Icons.Paste, ["Keep source formatting"] = Icons.Paste, ["Match the message"] = Icons.Paste, ["Text only"] = Icons.Page, ["Plain text"] = Icons.Page, ["Select all"] = Icons.All, ["Copy text"] = Icons.Copy, ["Copy link"] = Icons.Copy, ["Copy address"] = Icons.Copy, ["Open link"] = Icons.OpenWindow, ["Edit link"] = Icons.Edit, ["Remove link"] = Icons.Close,
        ["Undo"] = Icons.Undo, ["Redo"] = Icons.Redo, ["Find in this email"] = Icons.Search, ["Zoom"] = Icons.Zoom, ["Preview"] = Icons.Eye, ["Remove"] = Icons.Close, ["Save all attachments"] = Icons.Save, ["Show in folder"] = Icons.Folder,
        ["Bold"] = Icons.Bold, ["Italic"] = Icons.Italic, ["Underline"] = Icons.Underline, ["Strikethrough"] = Icons.Strike, ["Bullets"] = Icons.Bullets, ["Clear formatting"] = Icons.Eraser, ["Format painter"] = Icons.Painter, ["Quote"] = Icons.Quote,
        ["Insert"] = Icons.Add, ["Select"] = Icons.All, ["Cell shading"] = Icons.Highlight, ["Synonyms"] = Icons.Book, ["Mention "] = Icons.Person,
        ["Attach files"] = Icons.Attach, ["Compress"] = Icons.Shrink, ["Attach an email"] = Icons.Mail, ["Link"] = Icons.Link, ["Signature"] = Icons.Signature, ["Edit signatures"] = Icons.Signature, ["Table"] = Icons.Table, ["Picture"] = Icons.Picture, ["From"] = Icons.Person,
        ["Open message file"] = Icons.FolderOpen, ["Rules"] = Icons.Filter, ["Automatic replies"] = Icons.Away, ["People"] = Icons.Person, ["Manage accounts"] = Icons.Person, ["Account settings"] = Icons.Settings, ["Add account"] = Icons.AddPerson, ["Sign in again"] = Icons.Lock, ["Remove from this PC"] = Icons.Delete, ["New mail from this account"] = Icons.Edit, ["All accounts"] = Icons.Mail, ["Mailbox"] = Icons.Inbox, ["More search terms"] = Icons.Search,
        ["Importance"] = Icons.Important, ["Sensitivity"] = Icons.Lock, ["Format"] = Icons.Page, ["Text"] = Icons.FontGrow, ["Paragraph"] = Icons.AlignLeft, ["Clipboard"] = Icons.Paste,
        ["More time zones"] = Icons.Globe, ["More colours"] = Icons.Highlight
    };
    /// <summary>The sign for a row, by its words. A name that ends in a word of the user's own, such as a folder's, is found by its beginning.</summary>
    static string? Glyph(string name)
    {
        var plain = name.TrimEnd('…', '.', ' '); if (signs.TryGetValue(plain, out var known)) return known;
        foreach (var (start, sign) in signs) if (start.EndsWith(' ') || start.EndsWith('(')) if (name.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return sign;
        return name.StartsWith("Undo ", StringComparison.Ordinal) ? Icons.Undo : null;
    }
    public static UIElement? For(string name) => Glyph(name) is { } glyph ? Obey(Symbol(glyph)) : null;
    /// <summary>Gives a row that opens another menu its sign.</summary>
    public static MenuItem Signed(this MenuItem item) { if (item.Icon == null && !item.IsCheckable && item.Header is string name) item.Icon = For(name.Replace("__", "_")); return item; }

    /// <summary>Makes a sign follow the row it stands in. Only what has a colour of the app does. A dot or a patch shows a colour of its own, and that is what the row is about.</summary>
    public static UIElement Obey(UIElement icon)
    {
        switch (icon)
        {
            case TextBlock text: Follow(text, TextBlock.ForegroundProperty); break;
            case Shape shape: Follow(shape, Shape.StrokeProperty); Follow(shape, Shape.FillProperty); break;
            case Panel panel: foreach (UIElement part in panel.Children) Obey(part); break;
            case Decorator { Child: { } child }: Obey(child); break;
        }
        return icon;
    }
    static readonly Dictionary<(System.Type, DependencyProperty, string), Style> rules = [];
    static void Follow(FrameworkElement on, DependencyProperty brush)
    {
        if (on.Style != null || Key(on.ReadLocalValue(brush)) is not { } rest || rest is not ("Ink" or "Sub" or "Accent" or "ReplyPurple" or "ForwardBlue")) return;
        if (rest == "Ink") rest = "Sub";
        if (!rules.TryGetValue((on.GetType(), brush, rest), out var rule))
        {
            rule = new Style(on.GetType()); rule.Setters.Add(new Setter(brush, new DynamicResourceExtension(rest)));
            Binding Row(string of) => new(of) { RelativeSource = new(RelativeSourceMode.FindAncestor, typeof(MenuItem), 1), FallbackValue = of != "IsHighlighted" };
            rule.Triggers.Add(new DataTrigger { Binding = Row("IsHighlighted"), Value = true, Setters = { new Setter(brush, new DynamicResourceExtension("Accent")) } });
            rule.Triggers.Add(new DataTrigger { Binding = Row("IsEnabled"), Value = false, Setters = { new Setter(UIElement.OpacityProperty, .45) } });
            rules[(on.GetType(), brush, rest)] = rule;
        }
        on.ClearValue(brush); on.Style = rule;
    }
    static string? Key(object local) => local is Expression e ? (new ResourceReferenceExpressionConverter().ConvertTo(e, typeof(MarkupExtension)) as DynamicResourceExtension)?.ResourceKey as string : null;
}
