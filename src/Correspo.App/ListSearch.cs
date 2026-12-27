using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Controls.Primitives;

namespace Correspo.Shell;

/// <summary>
/// The search field above a message list: the field, what it suggests while a search expression is typed, and its filter menu.
/// What is found is the list's business. The text is the only record of what is being filtered, so the menu and the dot on its button read it and never keep a state of their own.
/// </summary>
public sealed class ListSearch
{
    /// <summary>One line of the suggestions: what is put into the field, and how the line reads.</summary>
    public sealed record Offer(string Insert, string Title, string Detail, MailAddress? Person = null, string? Glyph = null);
    /// <summary>A person of the list, with every way their name and address are written in it, in the words the search reads.</summary>
    internal sealed record Seen(MailAddress Person, string[][] Written);
    /// <param name="Behalf">People in whose name somebody else wrote. The search finds them as senders too.</param>
    internal sealed record Known(IReadOnlyList<Seen> From, IReadOnlyList<Seen> To, IReadOnlyList<Seen> Cc, IReadOnlyList<string> Categories, IReadOnlyList<Seen> Behalf, IReadOnlyList<string> Subjects);
    sealed class Tally(MailAddress person) { public MailAddress Person = person; public int Count; public readonly HashSet<MailAddress> Written = []; }

    const int Most = 8;
    // The expressions the field offers by name. The search itself understands more, all of what the search for all mail does.
    static readonly (string Term, string Reads, string[] Words)[] expressions =
    [
        ("from:", "From a person", ["from", "sender"]), ("to:", "Sent to a person", ["to"]), ("cc:", "Copied to a person", ["cc", "copy", "copied"]), ("subject:", "Words in the subject", ["subject"]),
        ("has:attachment", "With attachments", ["has", "attachment", "attachments", "files"]), ("is:unread", "Not read yet", ["is", "unread"]), ("is:flagged", "Flagged", ["is", "flagged", "flag"]),
        ("before:", "Received before a day", ["before"]), ("after:", "Received after a day", ["after", "since"]), ("category:", "In a category", ["category", "categories"]),
    ];
    static readonly string[] days = ["today", "yesterday", "this week", "last week", "this month", "last month"];
    static readonly Regex term = new("""(?<![\w"])(from|to|cc|subject|body|attachments?|has|is|before|after|category|categories|received|sent|hasattachments?|isread|read|isflagged|flagged|importance|folder|account):(?=\s*[^\s])""", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        unfinished = new("""(?<![\w"])[A-Za-z]+:"?$""", RegexOptions.Compiled), tokens = new("""(?:[A-Za-z]+:)?"[^"]*"?|\S+""", RegexOptions.Compiled);

    readonly TextBox box = new();
    readonly Button filter;
    readonly FrameworkElement dot;
    readonly SuggestCard card;
    (object Source, Task<Known> People)? counted;
    bool setting;

    public Border Frame { get; }
    public TextBox Box => box;
    public string Text => box.Text;
    /// <summary>The words to search for. An expression that still lacks its value isn't searched as a word while it is being typed.</summary>
    public string Applied => unfinished.Replace(box.Text.TrimEnd(), "").Trim() is var text && Says(text) ? text : "";
    /// <summary>A lone sign, such as a colon, a star or an open bracket, asks for nothing yet. Neither does OR on its own. The list stays whole and doesn't call itself matches.</summary>
    static bool Says(string text)
    {
        foreach (string word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (word is not ("OR" or "AND" or "NOT") && word.EnumerateRunes().Any(System.Text.Rune.IsLetterOrDigit)) return true;
        return false;
    }
    public bool Open => card.Open;
    /// <summary>The text changed by the user's hand: typing, a suggestion, the filter menu or the clear button.</summary>
    public event Action? Typed;
    /// <summary>Enter or the down arrow with no suggestion chosen: on to the results.</summary>
    public event Action? Entered;
    /// <summary>Esc in a field that is already empty.</summary>
    public event Action? Left;
    /// <summary>The headers of the whole list, before any search. People and categories are suggested from them.</summary>
    public Func<IReadOnlyList<MessageHeader>> Basis { get; set; } = () => [];
    /// <summary>The user's own address, for "To me".</summary>
    public Func<string?> Me { get; set; } = () => null;
    /// <summary>The mailbox the list is in and the account that asks it, for the pictures of the people it suggests.</summary>
    public Func<(Workspace? Work, string Account)?> Mailbox { get; set; } = () => null;

    public ListSearch(string hint, string keys)
    {
        Frame = Tools.SearchField(box, hint, Clear);
        box.ToolTip = $"{hint}  {keys}";
        var mark = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, -1, -3, 0), Visibility = Visibility.Hidden, IsHitTestVisible = false };
        mark.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentFill"); mark.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Search"); mark.StrokeThickness = 1; dot = mark;
        var icon = new Grid(); icon.Children.Add(Symbol(Icons.Filter, "Sub")); icon.Children.Add(mark);
        filter = IconButton("Filter", icon, () => { }); filter.Cursor = Cursors.Arrow; filter.Click += (_, _) => OpenFilter();
        // The field was built by the shell's helper. The filter joins it at the very end, after the clear button.
        if (Frame.Child is DockPanel row) { DockPanel.SetDock(filter, Dock.Right); row.Children.Insert(1, filter); }

        card = new(box, Frame, OffersAsync, Accept, () => Mailbox());
        box.TextChanged += (_, _) =>
        {
            dot.Visibility = term.IsMatch(box.Text) ? Visibility.Visible : Visibility.Hidden;
            filter.ToolTip = dot.Visibility == Visibility.Visible ? "Filter, in use" : "Filter";
            if (setting) return;
            Typed?.Invoke();
            card.Soon();
        };
        box.PreviewKeyDown += Keys;
    }

    /// <summary>Puts a text into the field without saying that the user typed it.</summary>
    public void Set(string text) { setting = true; box.Text = text; setting = false; Hide(); }
    public void Clear() { if (box.Text.Length > 0) box.Text = ""; Hide(); }
    public void Focus() { box.Focus(); box.SelectAll(); }
    void Hide() => card.Hide();

    // ---- The filter menu -----------------------------------------------------------------------------------------------

    static IEnumerable<string> Tokens(string text) => tokens.Matches(text).Select(m => m.Value);
    bool Has(string token) => Tokens(box.Text).Any(t => string.Equals(t, token, StringComparison.OrdinalIgnoreCase));
    /// <summary>Outlook's filters. Each one is a search expression, added to the text or taken out of it.</summary>
    IEnumerable<Control> Menu()
    {
        // The system's menu draws a tick only for an item that can be ticked.
        MenuItem Switch(string name, string token, string? shown = null) { var item = Option(name, () => Toggle(token), shown ?? token, check: Has(token)); item.IsCheckable = true; return item; }
        yield return Switch("Unread", "is:unread").Id("Filter.Unread");
        yield return Switch("Flagged", "is:flagged").Id("Filter.Flagged");
        yield return Switch("Has attachments", "has:attachment").Id("Filter.Files");
        // The hint names the expression. The address it is written with would make the menu wider than the list.
        if (Me() is { Length: > 0 } me) yield return Switch("To me", "to:" + me, "to:").Id("Filter.ToMe");
        yield return new Separator();
        yield return Option("From…", () => Begin("from:"), "from:").Id("Filter.From");
    }
    void Toggle(string token)
    {
        // An expression that still waits for its value gives way to the filter. Left in front of it, it would take the filter for its value.
        string now = unfinished.Replace(box.Text, "").TrimEnd();
        string text = Has(token) ? string.Join(' ', Tokens(now).Where(t => !string.Equals(t, token, StringComparison.OrdinalIgnoreCase))) : (now + " " + token).TrimStart();
        box.Text = text; box.CaretIndex = text.Length;
    }
    /// <summary>Starts an expression that needs a value, with the caret where the value goes and the suggestions for it open.</summary>
    void Begin(string expression)
    {
        string text = (unfinished.Replace(box.Text, "").TrimEnd() + " " + expression).TrimStart();
        setting = true; box.Text = text; setting = false;
        // The menu hands the keyboard back as it closes. The field takes it after that.
        box.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { box.Focus(); box.CaretIndex = box.Text.Length; _ = SuggestAsync(); });
    }

    // ---- Suggestions ---------------------------------------------------------------------------------------------------

    /// <summary>The expression the caret is in: where it starts, its name when it has one, and what has been typed of its value.</summary>
    internal static (int Start, string Name, string Value) Token(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length); int start = caret;
        bool quoted = text.AsSpan(0, caret).Count('"') % 2 == 1;
        if (quoted) start = text.LastIndexOf('"', caret - 1);
        while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
        string token = text[start..caret]; int colon = token.IndexOf(':');
        return colon > 0 && token.AsSpan(0, colon).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ") < 0 ? (start, token[..colon].ToLowerInvariant(), token[(colon + 1)..].TrimStart('"')) : (start, "", quoted ? "" : token);
    }
    internal static bool Starts(string text, string typed)
    {
        if (typed.Length == 0) return true;
        var compare = CultureInfo.InvariantCulture.CompareInfo; const CompareOptions loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        for (int at = compare.IndexOf(text, typed, loose); at >= 0 && at < text.Length; at = at + 1 < text.Length ? compare.IndexOf(text, typed, at + 1, loose) : -1)
            if (at == 0 || !char.IsLetterOrDigit(text[at - 1])) return true;
        return false;
    }
    internal static string Quoted(string value) => value.Any(c => char.IsWhiteSpace(c) || c is '(' or ')') ? $"\"{value}\"" : value;
    /// <summary>
    /// What stands for a person in the field. Their name in quotes, when in this list it finds all of their mail and nobody else's.
    /// Somebody who writes under two names, or whose name is the beginning of another person's, goes in as the address, which is theirs alone.
    /// </summary>
    static string Means(Seen who, IReadOnlyList<Seen> everyone)
    {
        var p = who.Person;
        string[] name = p.Name.Length == 0 || p.Display.Any(c => c is '"' or '\u201C' or '\u201D' or '\u201E' or '\u00AB' or '\u00BB') ? [] : PersonWords.Of(p.Display);
        bool theirs = name.Length > 0 && who.Written.All(w => PersonWords.Holds(w, name)) && !everyone.Any(o => !o.Person.Same(p.Address) && o.Written.Any(w => PersonWords.Holds(w, name)));
        return theirs ? $"\"{p.Display}\"" : Quoted(p.Address);
    }

    /// <summary>Counts once who wrote and who received the mail of a list, most frequent first. The list can be long, so this happens away from the window.</summary>
    Task<Known> PeopleAsync()
    {
        var headers = Basis();
        if (counted is { } have && ReferenceEquals(have.Source, headers)) return have.People;
        var task = Task.Run(() => Count(headers)); counted = (headers, task); return task;
    }
    internal static Known Count(IReadOnlyList<MessageHeader> headers)
    {
        var from = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase); var to = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase);
        var cc = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase); var behalf = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase); var categories = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); var subjects = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        static void Add(Dictionary<string, Tally> into, MailAddress p)
        {
            if (p.Address.Length == 0) return;
            if (!into.TryGetValue(p.Address, out var entry)) into[p.Address] = entry = new(p); else if (entry.Person.Name.Length == 0) entry.Person = p;
            entry.Count++; entry.Written.Add(p);
        }
        foreach (var h in headers)
        {
            if (!h.Draft) { Add(from, h.From); if (h.Sender is { } sender) Add(behalf, sender); }
            foreach (var p in h.To) Add(to, p); foreach (var p in h.Cc) Add(cc, p);
            if (h.Subject.Length > 0 && SubjectText.Display(h.Subject) is { Length: > 0 } name) subjects[name] = subjects.GetValueOrDefault(name) + 1;
            foreach (var c in h.Categories) categories[c] = categories.GetValueOrDefault(c) + 1;
        }
        static IReadOnlyList<Seen> Ranked(Dictionary<string, Tally> d) => [.. d.Values.OrderByDescending(v => v.Count).ThenBy(v => v.Person.Display, StringComparer.CurrentCultureIgnoreCase).Select(v => new Seen(v.Person, [.. v.Written.Select(PersonWords.Of)]))];
        return new Known(Ranked(from), Ranked(to), Ranked(cc), [.. categories.OrderByDescending(c => c.Value).Select(c => c.Key)], Ranked(behalf), [.. subjects.OrderByDescending(s => s.Value).Select(s => s.Key)]);
    }
    const int MostPeople = 4, MostSubjects = 3;
    /// <summary>For a bare word: what it may be the start of, the people called so, the subjects, and last those who only have it in their address.</summary>
    internal static IReadOnlyList<Offer> Ordered(string value, IReadOnlyList<Offer> people, IEnumerable<string> subjects) => [.. Terms(value), .. people.Where(o => Starts(o.Person!.Display, value)), .. Subjects(subjects, value), .. people.Where(o => !Starts(o.Person!.Display, value))];
    internal static IEnumerable<Offer> Terms(string value) => expressions.Where(e => e.Words.Any(w => w.StartsWith(value, StringComparison.OrdinalIgnoreCase))).Select(e => new Offer(e.Term, e.Term, e.Reads));
    internal static bool Person(MailAddress p, string value) => Starts(p.Display, value) || Starts(p.Address, value);
    internal static Offer Of(string name, MailAddress p, string means) => new($"{name}:{means}", p.Display, p.Name.Length > 0 ? p.Address : "", p);
    internal static IEnumerable<Offer> Subjects(IEnumerable<string> names, string value) => names.Where(s => Starts(s, value) && !s.Contains('"')).Take(MostSubjects).Select(s => new Offer($"subject:{Quoted(s)}", s, "", null, Icons.Folder));
    internal async Task<IReadOnlyList<Offer>> OffersAsync(string text, int caret)
    {
        var (_, name, value) = Token(text, caret);
        IEnumerable<Offer> Values(string[] values) => values.Where(v => Starts(v, value) && !string.Equals(v, value, StringComparison.OrdinalIgnoreCase)).Select(v => new Offer($"{name}:{Quoted(v)}", v, ""));
        switch (name)
        {
            case "subject": return [.. (await PeopleAsync()).Subjects.Where(s => Starts(s, value)).Take(Most).Select(s => new Offer($"subject:{Quoted(s)}", s, "", null, Icons.Folder))];
            case "from" or "to" or "cc":
                var counts = await PeopleAsync(); var people = name == "from" ? counts.From : name == "to" ? counts.To : counts.Cc;
                IReadOnlyList<Seen> everyone = name == "from" ? [.. people, .. counts.Behalf] : people;
                return [.. people.Where(s => Starts(s.Person.Display, value) || Starts(s.Person.Address, value)).Take(Most)
                    .Select(s => new Offer($"{name}:{Means(s, everyone)}", s.Person.Display, s.Person.Name.Length > 0 ? s.Person.Address : "", s.Person))];
            case "has": return [.. Values(["attachment"])];
            case "is": return [.. Values(["unread", "read", "flagged"])];
            case "before" or "after": return [.. Values(days)];
            case "category" or "categories": return [.. Values([.. (await PeopleAsync()).Categories]).Take(Most)];
            // A bare word offers the expressions it could be the start of, then the people and the subjects of the list. One letter is too little to guess from.
            case "" when value.Length > 1:
                var all = await PeopleAsync(); IReadOnlyList<Seen> senders = [.. all.From, .. all.Behalf];
                var wrote = all.From.Where(s => Person(s.Person, value)).Take(MostPeople).Select(s => Of("from", s.Person, Means(s, senders))).ToList(); var known = wrote.Select(o => o.Person!.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var got = all.To.Where(s => !known.Contains(s.Person.Address) && Person(s.Person, value)).Take(MostPeople - wrote.Count).Select(s => Of("to", s.Person, Means(s, all.To)));
                return Ordered(value, [.. wrote, .. got], all.Subjects);
            default: return [];
        }
    }
    internal Task SuggestAsync() => card.AskAsync();
    /// <summary>Puts an offer in the place of what was being typed. True when it still needs its value: the caret then stands right behind it.</summary>
    internal static bool Put(TextBox box, Offer o)
    {
        var (start, _, _) = Token(box.Text, box.CaretIndex);
        string head = box.Text[..start], tail = box.Text[Math.Min(box.Text.Length, box.CaretIndex)..], insert = o.Insert;
        bool open = insert.EndsWith(':'); if (!open && !tail.StartsWith(' ')) insert += " ";
        box.Text = head + insert + tail; box.CaretIndex = head.Length + insert.Length; return open;
    }
    internal void Accept(Offer o)
    {
        setting = true; bool open = Put(box, o); setting = false;
        Typed?.Invoke();
        if (open) _ = SuggestAsync(); else Hide();
    }
    void Keys(object sender, KeyEventArgs e)
    {
        if (card.Key(e.Key)) { e.Handled = true; return; }
        switch (e.Key)
        {
            // Esc closes the suggestions first, clears the field second and leaves it third.
            case Key.Escape when box.Text.Length > 0: Clear(); e.Handled = true; break;
            case Key.Escape: Left?.Invoke(); e.Handled = true; break;
            case Key.Enter or Key.Down: Hide(); Entered?.Invoke(); e.Handled = true; break;
        }
    }
    /// <summary>The filters belong to the field, so their menu opens under it and inside the pane of the list, not from the button out over the pane beside it.</summary>
    internal ContextMenu OpenFilter() { Hide(); return PopUnder(Frame, Menu()); }
#if CHECKS
    internal ListBox Suggestions => card.Options;
    internal Button FilterButton => filter;
    internal bool Marked => dot.Visibility == Visibility.Visible;
    internal FrameworkElement Card => card.Card;
    internal IEnumerable<Control> FilterMenu() => Menu();
    /// <summary>Types as a person does: in the field, the text with the caret behind it, and the suggestions that follow.</summary>
    internal async Task TypeAsync(string text) { box.Focus(); box.Text = text; box.CaretIndex = text.Length; await SuggestAsync(); }
#endif
}
