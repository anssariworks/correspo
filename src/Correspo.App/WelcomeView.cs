using System.Windows.Automation;
using System.Windows.Media.Animation;
using Correspo.SignIn;

namespace Correspo.Shell;

/// <summary>
/// What a new person sees first. The mail window builds itself in front of them, one column at a time, out of the rows the program really uses. Each column arrives because they chose something in the one before,
/// so by the time they sign in they have already used Correspo.
/// </summary>
sealed class WelcomeView : DockPanel
{
    sealed record Letter(string From, string To, string Subject, double HoursAgo, string Text, bool Mine = false, bool Unread = false, string? File = null);
    static readonly Letter[] letters =
    [
        new("Priya Raman", "You", "Harbour Museum | Opening night", 1, "The caterer can do 140 people if we confirm by Thursday. The terrace is only covered on the north side, so I would keep the drinks inside.\n\nShall I confirm?", Unread: true),
        new("Tom Ellery", "You, Priya Raman", "Harbour Museum | Opening night", 5, "Here is the guest list with the latest changes. Eleven people have not answered yet, and three of them asked about parking.", File: "Guest list.xlsx"),
        new("You", "Priya Raman", "Harbour Museum | Opening night", 26, "Could you ask the caterer for a price for 140 instead of 120? We may need the terrace as well.", true),
        new("Priya Raman", "You", "Harbour Museum | Opening night", 29, "The caterer’s first price is attached. It is for 120 people, with staff until eleven.", File: "Quote 0418.pdf"),
        new("Leen Qasim", "You", "مراجعة النسخة العربية", 3, "راجعت الصفحات الثماني الأولى. هناك ملاحظتان على العناوين، والباقي جاهز للطباعة.", Unread: true),
        new("You", "Leen Qasim", "مراجعة النسخة العربية", 30, "شكراً يا لين. هل تكفي نهاية الأسبوع للمراجعة؟", true),
        new("Jonas Weber", "You", "Lease for the second floor", 8, "The landlord agrees to five years and pays for the new windows. The only open point is the date we get the keys.\n\nI have marked it on page 4.", File: "Lease draft 3.docx"),
        new("You", "Jonas Weber", "Lease for the second floor", 50, "Five years is fine with us, as long as the windows are done before we move in.", true),
        new("Nina Abara", "You", "Lunch on Friday?", 20, "I am in town on Friday. Is the place by the station still open?"),
        new("Tom Ellery", "You", "Printer on the third floor", 47, "It works again. The paper tray was in upside down.")
    ];
    static readonly (string Title, string Text)[] steps =
    [
        ("Every subject has its own folder", "Correspo makes these folders from your mail and keeps them up to date by itself. You have nothing to file. Choose one to look inside."),
        ("Every email has its own row", "Nothing is folded into a conversation. Your question from yesterday and the answer from today are two rows, and you open exactly the one you mean. Choose one."),
        ("You read it without losing your place", "The folders and the list stay where they are. A reply opens here too, in this same column. Look around as long as you like, then add your mailbox.")
    ];
    readonly FrameWindow window; readonly Desk desk;
    readonly Grid body = new(), stage = new(); readonly Border[] panes = [new(), new(), new()]; readonly TextBlock[] promises = [Wrapped(""), Wrapped("The emails of the subject you choose", "Sub", Type.Body), Wrapped("The email you open", "Sub", Type.Body)];
    readonly TextBlock title = Wrapped("", "Ink", 30), text = Wrapped("", "Sub", Type.Title), count = LabelText("", "Sub", Type.Secondary);
    readonly VirtualList subjects = new("SubjectRow"), messages = new("MessageRow"); readonly Rows<SubjectItem> folders = new(); readonly Rows<MessageItem> rows = new();
    readonly DockPanel tour = new(); readonly Button next, previous, skip; readonly TextBlock listTitle = LabelText("", "Ink", Type.Title, true), listCount = LabelText("", "Sub", Type.Caption); readonly StackPanel reader = new(); readonly ScrollViewer readerView = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    readonly DateTimeOffset now; Grid? signIn; bool filling;
    /// <summary>Where the first email will be, one is being written until then.</summary>
    readonly Border hand = new() { IsHitTestVisible = false }; internal Handwriting? Hand => hand.Child as Handwriting;
    /// <summary>0, 1 and 2 are the columns of the window. 3 is the sign-in page.</summary>
    internal int Step { get; private set; } = -1;
    internal SignInView? SignIn { get; private set; }
    internal VirtualList Subjects => subjects; internal VirtualList Messages => messages; internal Button Next => next; internal Button Skip => skip; internal string Heading => title.Text; internal Border Pane(int i) => panes[i];
    internal string ReaderText => string.Join("\n", reader.Children.OfType<TextBlock>().Select(t => t.Text));
    public event Action<string>? Chosen;
    /// <summary>Set when there is already a mailbox to go back to.</summary>
    public Action? Leave { get; init; }

    public WelcomeView(FrameWindow window)
    {
        (this.window, desk, now) = (window, window.Desk, window.Desk.Clock.GetLocalNow()); this.Tint("Bar").Id("Welcome").Named("Introduction to Correspo");
        var mark = new Image { Width = 26, Height = 26, Source = System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri("pack://application:,,,/Correspo;component/correspo.ico"), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.OrderBy(f => f.PixelWidth).First(f => f.PixelWidth >= 48) };
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality); var name = LabelText("Correspo", "Ink", Type.Title, true); name.Margin = new(Space.X3, 0, 0, 0);
        skip = Btn("Skip the introduction", LabelText("Skip to sign-in", "Accent"), () => Go(3)).Id("Welcome.Skip"); skip.ToolTip = null;
        var top = new DockPanel { Margin = new(Space.X8, 0, Space.X6, 0), Height = 40 }; top.DockIn(skip, Dock.Right); var brand = Line(mark, name); brand.VerticalAlignment = VerticalAlignment.Center; top.DockIn(brand); this.DockIn(top, Dock.Top);

        title.FontWeight = FontWeights.SemiBold; title.LineHeight = 38; title.Id("Welcome.Title"); AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1); AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite); text.LineHeight = 24; text.MaxWidth = 720; text.HorizontalAlignment = HorizontalAlignment.Left; text.Margin = new(0, Space.X2, 0, 0); text.MinHeight = 48;
        previous = Btn("Back", "Back", () => Go(Step - 1)).Id("Welcome.Back"); previous.ToolTip = null; previous.MinWidth = 80; previous.Margin = new(0, 0, Space.X2, 0);
        next = Btn("Next", "Next", () => Go(Step + 1), "Primary").Id("Welcome.Next"); next.ToolTip = null; next.MinWidth = 120; next.IsDefault = true; count.VerticalAlignment = VerticalAlignment.Center; count.Margin = new(0, 0, Space.X4, 0);
        var say = new StackPanel(); say.Children.Add(title); say.Children.Add(text); var go = Line(count, previous, next); go.VerticalAlignment = VerticalAlignment.Bottom; go.Margin = new(Space.X8, 0, 0, 0);
        var head = new DockPanel { Margin = new(Space.X8, Space.X6, Space.X6, Space.X6) }; head.DockIn(go, Dock.Right); head.DockIn(say); tour.DockIn(head, Dock.Top);
        BuildStage(); tour.DockIn(stage); body.Children.Add(tour); this.DockIn(body); SizeChanged += (_, _) => Fit(); Go(0);
    }

    void BuildStage()
    {
        stage.Margin = new(Space.X2, 0, Space.X2, Space.X2);
        for (int i = 0; i < 3; i++)
        {
            stage.ColumnDefinitions.Add(new()); var p = panes[i]; p.Tint("Paper"); p.CornerRadius = new(desk.Pref.Rounded ? Metric.PanelRadius : 0); p.Margin = new(i == 0 ? 0 : Space.X2, 0, 0, 0); promises[i].Margin = new(Space.X5, Space.X4, Space.X4, 0); promises[i].VerticalAlignment = VerticalAlignment.Top;
            var both = new Grid(); both.Children.Add(i switch { 0 => Side(), 1 => List(), _ => readerView }); both.Children.Add(promises[i]); if (i == 2) both.Children.Add(hand); p.Child = both; stage.Children.Add(p.At(0, i));
        }
        reader.Margin = new(Metric.ReaderText, Metric.ReaderTop, Metric.ReaderText, Metric.ReaderTop); readerView.Content = reader;
        messages.SetValue(MessageRowView.LookProperty, new RowLook(desk.Pref.Compact, true, SearchWords.None));
        messages.ItemsSource = rows; subjects.ItemsSource = folders; subjects.Named("Subjects").Id("Welcome.Subjects"); messages.Named("Emails in this folder").Id("Welcome.Messages"); subjects.Speed = messages.Speed = () => desk.Pref.ScrollSpeed;
        folders.Replace([.. letters.GroupBy(l => l.Subject).Select(g => new SubjectItem(new SubjectFolder(g.Key, g.Key, g.Count(), g.Count(l => l.Unread), now.AddHours(-g.Min(l => l.HoursAgo)), "", false)))]);
        subjects.SelectionChanged += (_, _) => { if (filling || subjects.SelectedItem is not SubjectItem s) return; Fill(s.Folder.Name); if (Step == 0) Go(1); else if (Step == 2) messages.SelectedIndex = 0; };
        messages.SelectionChanged += (_, _) => { if (filling || messages.SelectedItem is not MessageItem m) return; Read(m); if (Step == 1) Go(2); };
    }
    DockPanel Side()
    {
        var head = LabelText("Subjects", "Ink", Type.Title, true); head.Margin = new(Space.X4, Space.X4, Space.X4, Space.X3); var panel = new DockPanel(); panel.DockIn(head, Dock.Top); panel.DockIn(subjects); return panel;
    }
    DockPanel List()
    {
        var head = new StackPanel { Margin = new(Space.X5, Space.X4, Space.X4, Space.X3) }; head.Children.Add(listTitle); head.Children.Add(listCount); listCount.Margin = new(0, 2, 0, 0); var panel = new DockPanel(); panel.DockIn(head, Dock.Top); panel.DockIn(messages); return panel;
    }

    void Fill(string subject)
    {
        filling = true; var found = letters.Where(l => l.Subject == subject).OrderBy(l => l.HoursAgo).ToList(); listTitle.Bidi(subject); listCount.Text = Plural(found.Count, "message");
        static string At(string name) => name == "You" ? "you@correspo.example" : name.ToLowerInvariant().Replace(' ', '.') + "@correspo.example";
        rows.Replace([.. found.Select((l, i) => new MessageItem(new MessageRow(new MessageHeader { Key = new("", subject + i), FolderId = "", From = new(l.From, At(l.From)), To = [.. l.To.Split(", ").Select(n => new MailAddress(n, At(n)))], Outgoing = l.Mine, Subject = l.Subject, Preview = l.Text.Replace("\n", " "), Unread = l.Unread, Received = now.AddHours(-l.HoursAgo), Sent = now.AddHours(-l.HoursAgo), AttachmentNames = l.File != null ? [l.File] : [] }, "", ""), now))]);
        messages.SelectedIndex = -1; reader.Children.Clear(); filling = false;
    }
    void Read(MessageItem m)
    {
        var h = m.Header; var letter = letters.First(l => l.Subject == h.Subject && l.From == h.From.Name && now.AddHours(-l.HoursAgo) == h.Received); reader.Children.Clear(); readerView.ScrollToTop();
        var subject = Wrapped("", "Ink", Type.Subject); subject.FontWeight = FontWeights.SemiBold; subject.Bidi(h.Subject); reader.Children.Add(subject);
        var face = new Border { Width = 40, Height = 40, CornerRadius = new(20), Margin = new(0, 0, Space.X3, 0) }; var initials = LabelText(ReaderView.Initials(h.From.Name), "Ink", Type.Secondary, true); initials.HorizontalAlignment = HorizontalAlignment.Center; face.Child = initials; Faces.Show(face, initials, null, "", h.From);
        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; who.Children.Add(LabelText(h.From.Name, "Ink", Type.Body, true)); who.Children.Add(LabelText("To " + letter.To, "Sub", Type.Secondary)); var when = LabelText(When.Short(h.Received, now), "Sub", Type.Secondary); when.VerticalAlignment = VerticalAlignment.Top;
        var line = new DockPanel { Margin = new(0, Space.X4, 0, Space.X4) }; line.DockIn(face); line.DockIn(when, Dock.Right); line.DockIn(who); reader.Children.Add(line);
        if (letter.File != null)
        {
            var chip = new Border { Padding = new(Space.X3, Space.X2, Space.X3, Space.X2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, Space.X4) }.Tint("Field"); chip.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius"); var clip = Symbol(Icons.Attach, "Sub", 14); clip.Margin = new(0, 0, Space.X2, 0); chip.Child = Line(clip, LabelText(letter.File)); reader.Children.Add(chip);
        }
        reader.Children.Add(Rule());
        foreach (var part in letter.Text.Split("\n\n")) { var p = Wrapped("", "Ink", 15); p.LineHeight = 23; p.Bidi(part); p.Margin = new(0, Space.X4, 0, 0); reader.Children.Add(p); }
        m.Update(new MessageRow(h with { Unread = false }, "", ""), now);
    }

    internal void Go(int step)
    {
        if (step < 0 || step == Step) return;
        int before = Step; Step = step; tour.Show(step < 3); skip.Show(step < 3 || Leave != null); ((TextBlock)skip.Content).Text = step < 3 ? "Skip to sign-in" : "Back to my mail"; if (step == 3) { skip.Named("Back to my mail"); skip.Click -= Away; skip.Click += Away; }
        if (step == 3) { ShowSignIn(); return; }
        signIn?.Show(false); if (before == 3) skip.Click -= Away;
        (title.Text, text.Text) = steps[step]; count.Text = $"{step + 1} of 3"; previous.Show(step > 0); ((ContentControl)next).Content = step == 2 ? "Add your mailbox" : "Next"; next.Named(step == 2 ? "Add your mailbox" : "Next");
        if (step >= 1 && subjects.SelectedIndex < 0) { filling = true; subjects.SelectedIndex = 0; filling = false; Fill(((SubjectItem)subjects.SelectedItem!).Folder.Name); }
        if (step == 2 && messages.SelectedIndex < 0) { filling = true; messages.SelectedIndex = 0; filling = false; Read((MessageItem)messages.SelectedItem!); }
        if (step == 1 && before == 2 || step == 0) { filling = true; messages.SelectedIndex = -1; if (step == 0) subjects.SelectedIndex = -1; filling = false; }
        for (int i = 0; i < 3; i++) Place(i, i <= step, i == step && before == step - 1 && before >= 0);
    }
    void Away(object sender, RoutedEventArgs e) => Leave?.Invoke();
    void Scribble(bool on)
    {
        if (!on) { Hand?.Stop(); hand.Child = null; return; }
        if (Hand != null) return;
        var lines = Handwriting.InTheme("Parent"); lines.Margin = new(Space.X5, Space.X8 * 2, 0, 0); hand.Child = lines; if (window.Motion) { if (lines.IsLoaded) lines.Start(); else lines.Loaded += (_, _) => { if (Hand == lines) lines.Start(); }; }
    }
    /// <summary>A column that is still to come keeps its place and says what it will hold, so nothing moves when it arrives.</summary>
    void Place(int i, bool there, bool arrives)
    {
        var inside = (FrameworkElement)((Grid)panes[i].Child).Children[0]; promises[i].Show(!there); if (i == 2) Scribble(!there); panes[i].Tint(there ? "Paper" : "Parent"); inside.Visibility = there ? Visibility.Visible : Visibility.Hidden; inside.BeginAnimation(OpacityProperty, null); inside.RenderTransform = null;
        if (!arrives || !window.Motion) return;
        var shift = new TranslateTransform(); inside.RenderTransform = shift; var ease = new QuinticEase { EasingMode = EasingMode.EaseOut }; var time = TimeSpan.FromMilliseconds(420);
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-28, 0, time) { EasingFunction = ease }); inside.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    void ShowSignIn()
    {
        if (signIn != null) { signIn.Show(true); Fit(); return; }
        SignIn = new(window, null, true) { Margin = new(Space.X8 + Space.X4, Space.X8, 0, Space.X6) }; SignIn.Chosen += kind => Chosen?.Invoke(kind);
        var left = new Border { Child = SignIn, Margin = new(Space.X2, Space.X6, Space.X2, Space.X2) }.Tint("Paper"); left.CornerRadius = new(desk.Pref.Rounded ? Metric.PanelRadius : 0);
        var facts = new StackPanel { MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new(64, 0, 64, Space.X8) };
        var head = Wrapped("Where your mail goes", "Ink", 24); head.FontWeight = FontWeights.SemiBold; facts.Children.Add(head);
        foreach (var fact in new[] { "Straight from your mail service to this PC. There is no Correspo server in between, so nobody but you and your mail service sees it.", "The copy on this PC is what makes search quick and lets you read without a connection. Remove the account and the copy goes too.", "Windows encrypts your sign-in, for your Windows account on this PC only." })
        {
            var p = Wrapped(fact, "Sub", Type.Title); p.LineHeight = 24; p.Margin = new(0, Space.X4, 0, 0); facts.Children.Add(p);
        }
        signIn = new Grid(); signIn.ColumnDefinitions.Add(new() { Width = new(560) }); signIn.ColumnDefinitions.Add(new()); signIn.Children.Add(left); signIn.Children.Add(facts.At(0, 1)); body.Children.Add(signIn); Fit();
    }
    void Fit()
    {
        double all = ActualWidth; if (all <= 0) return;
        double side = all < 1100 ? 220 : 300, list = all < 1100 ? 288 : 376; stage.ColumnDefinitions[0].Width = new(side); stage.ColumnDefinitions[1].Width = new(list + Space.X2); stage.ColumnDefinitions[2].Width = new(1, GridUnitType.Star);
        title.FontSize = all < 1000 ? 24 : 30; title.LineHeight = all < 1000 ? 32 : 38;
        if (signIn == null) return;
        bool both = all >= 980; signIn.ColumnDefinitions[0].Width = both ? new(560) : new(1, GridUnitType.Star); signIn.ColumnDefinitions[1].Width = both ? new(1, GridUnitType.Star) : new(0);
    }
}
