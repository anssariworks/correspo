using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Correspo.Shell;

/// <summary>New mail, shown in the corner while the user works elsewhere. It never takes the keyboard and leaves by itself.</summary>
sealed class MailNotice : FrameWindow
{
    const int Most = 3;
#if CHECKS
    /// <summary>Stands in for what Windows reports, which depends on the desktop the checks run on.</summary>
    internal static Func<int>? State;
    internal static TimeSpan Stay = TimeSpan.FromSeconds(8);
#else
    static readonly TimeSpan Stay = TimeSpan.FromSeconds(8);
#endif
    readonly MainWindow main; readonly TextBlock caption; readonly StackPanel lines = new() { Margin = new(Space.X2, 0, Space.X2, Space.X3) };
    /// <summary>From the corner of the screen, and from a reminder that already stands there.</summary>
    const double Edge = Space.X4, Gap = Space.X2;
    readonly DispatcherTimer leave = new() { Interval = Stay };
    readonly List<MessageHeader> mail = [];
    internal IReadOnlyList<MessageHeader> Mail => mail;

    /// <summary>On its way out. A window that is closing can't be closed again, and going to an email closes this one from two sides at once.</summary>
    bool leaving;
    internal static MailNotice? Current(Desk desk) => desk.Windows.OfType<MailNotice>().FirstOrDefault(n => !n.leaving);
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e) { leaving = true; base.OnClosing(e); }
    internal void Leave() { if (!leaving) Close(); }
    /// <returns>Whether it was shown.</returns>
    public static bool Show(MainWindow main, IReadOnlyList<MessageHeader> fresh)
    {
        if (!Welcome) return false;
        var notice = Current(main.Desk); bool isNew = notice == null; notice ??= new(main);
        notice.Add(fresh);
        if (isNew) notice.Show();
        return true;
    }

    MailNotice(MainWindow main) : base(main.Desk, "New mail", 380, 120, 300, 60, false)
    {
        this.main = main; Desk.Windows.Add(this);
        ShowActivated = false; ShowInTaskbar = false; Topmost = true; Focusable = false; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.Manual;
        Band.Tint("Paper"); Root.Tint("Paper"); this.Tint("Paper");
        Button quiet = null!; quiet = IconButton("Quiet for a while", "\uE7ED", () => { leave.Stop(); Pop(quiet, (Control[])[Option("Quiet for an hour", () => Rest(Desk.Work.Now.AddHours(1))), Option("Quiet until tomorrow", () => Rest(Notices.Morning(Desk.Pref, Desk.Work.Now))), new Separator(), Option("Notification settings…", () => { Leave(); main.Restore(); Preferences.Open(main, Preferences.Notices); })]).Closed += (_, _) => { if (!leaving) leave.Start(); }; }).Id("Notice.Quiet"); Band.DockIn(quiet, Dock.Right);
        void Rest(DateTimeOffset until) { Leave(); Notices.Pause(Desk, until); }
        caption = Caption("New mail"); Root.DockIn(lines);
        // Without this style a click on the Close button would pull Correspo in front of the program the user is working in.
        SourceInitialized += (_, _) => { var handle = new WindowInteropHelper(this).Handle; _ = SetWindowLongPtr(handle, -20, GetWindowLongPtr(handle, -20) | 0x08000000 | 0x80); };
        SizeChanged += (_, _) => Place(); Loaded += (_, _) => { Width = Math.Min(380 * TextScale, SystemParameters.WorkArea.Width - Edge * 2); Place(); };
        leave.Tick += (_, _) => { if (!IsMouseOver) Leave(); }; leave.Start();
        Closed += (_, _) => { leave.Stop(); Desk.Windows.Remove(this); };
    }
    void Place()
    {
        var area = SystemParameters.WorkArea; double bottom = area.Bottom - Edge;
        // Reminders use the same corner and stay until they are answered.
        if (Application.Current.Windows.OfType<ReminderWindow>().FirstOrDefault(w => w.Desk == Desk && w.IsVisible) is { } other && other.Top - Gap - ActualHeight > area.Top) bottom = other.Top - Gap;
        Left = area.Right - ActualWidth - Edge; Top = bottom - ActualHeight;
    }
    void Add(IReadOnlyList<MessageHeader> fresh)
    {
        mail.InsertRange(0, fresh.Where(h => mail.All(m => m.Key != h.Key && (h.InternetMessageId.Length == 0 || m.InternetMessageId != h.InternetMessageId))).OrderByDescending(h => h.Received));
        leave.Stop(); leave.Start(); lines.Children.Clear();
        caption.Text = Title = mail.Count == 1 ? "New mail" : $"{mail.Count:N0} new messages";
        foreach (var h in mail.Take(Most)) lines.Children.Add(Row(h, mail.Count == 1 ? 3 : 1));
        if (mail.Count <= Most) return;
        var more = Btn("Show latest mail", LabelText($"And {mail.Count - Most:N0} more", "Accent", Type.Secondary), () => { Leave(); main.ShowLatest(); }).Id("Notice.More");
        more.HorizontalAlignment = HorizontalAlignment.Left; more.Padding = new(Space.X3, Space.X1, Space.X3, Space.X1); more.MinHeight = Metric.IconButton; more.ToolTip = null; lines.Children.Add(more);
    }
    /// <param name="words">How many lines of the text are shown. One email has room for more than three have.</param>
    FrameworkElement Row(MessageHeader h, int words)
    {
        string subject = SubjectText.Display(h.Subject) is { Length: > 0 } s ? s : "(No subject)";
        var who = LabelText("", "Ink", Type.Body, true); who.Bidi(h.From.Display); var what = LabelText("", "Ink", Type.Secondary); what.Bidi(subject); what.Margin = new(0, 2, 0, 0);
        var text = new StackPanel(); text.Children.Add(who); text.Children.Add(what); string first = string.Join(' ', h.Preview.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (first.Length > 0 && Desk.Pref.NoticeText)
        {
            var body = LabelText("", "Sub", Type.Secondary).Id("Notice.Text"); body.Bidi(first); body.Margin = new(0, 2, 0, 0); body.TextTrimming = TextTrimming.CharacterEllipsis;
            if (words > 1) { body.TextWrapping = TextWrapping.Wrap; body.LineHeight = 18; body.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; body.MaxHeight = 18 * words; }
            text.Children.Add(body);
        }
        var b = Btn($"{h.From.Display}: {subject}", text, () => { Leave(); main.Bring(h.Key); }).Id("Notice.Message");
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.Padding = new(Space.X3, Space.X2, Metric.IconButton + Space.X4, Space.X2); b.ToolTip = null;
        // Over the row and beside its words, so that a press on it is never taken for the row's own.
        var sign = new FlagSign(h.Flag.State == FlagState.Flagged ? FlagShape.Filled : FlagShape.Plain, Metric.Glyph); Button flag = null!;
        flag = IconButton("Flag", sign, () => _ = FlagAsync()).Id("Notice.Flag"); flag.HorizontalAlignment = HorizontalAlignment.Right; flag.VerticalAlignment = VerticalAlignment.Top; flag.Margin = new(0, Space.X2, Space.X2, 0); Say();
        var row = new Grid(); row.Children.Add(b); row.Children.Add(flag); return row;
        void Say() { string name = h.Flag.State == FlagState.Flagged ? "Remove the flag" : "Flag"; flag.Named(name).ToolTip = name; }
        async Task FlagAsync()
        {
            leave.Stop(); leave.Start(); flag.IsEnabled = false;
            try
            {
                await Commands.RunAsync(main, h.Flag.State == FlagState.Flagged ? MailCommand.ClearFlag : MailCommand.ToggleFlag, [new(h, "", h.Subject)]);
                if (Desk.Connected && await Desk.Work.Mailbox.HeaderAsync(h.Key, CancellationToken.None) is { } now) { int at = mail.FindIndex(m => m.Key == h.Key); h = now; if (at >= 0) mail[at] = now; }
            }
            catch (Exception ex) when (ex is MailException or ObjectDisposedException) { Desk.Record(ex); }
            finally { flag.IsEnabled = true; sign.Shape = h.Flag.State == FlagState.Flagged ? FlagShape.Filled : FlagShape.Plain; Say(); }
        }
    }

    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern nint SetWindowLongPtr(nint window, int index, nint value);
    /// <summary>The PC is locked or somebody else is signed in, so there is nobody to see a notice.</summary>
    internal static bool Away
    {
        get
        {
#if CHECKS
            if (State != null) return State() == 1;
#endif
            return SHQueryUserNotificationState(out int state) == 0 && state == 1;
        }
    }
    /// <summary>False during full-screen programs, games, presentations, quiet time and while the PC is locked.</summary>
    static bool Welcome
    {
        get
        {
#if CHECKS
            if (State != null) return State() == 5;
#endif
            return SHQueryUserNotificationState(out int state) != 0 || state == 5;
        }
    }
}
