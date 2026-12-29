namespace Correspo.Shell;

/// <summary>What a mailbox's automatic replies are doing at a given moment, in words.</summary>
static class AutoReply
{
    public static (bool Active, DateTimeOffset? End) End(AutomaticReplies r, DateTimeOffset now) => r.Mode switch
    {
        AutoReplyMode.On => (true, null),
        AutoReplyMode.Scheduled when r.Start <= now && now < r.End => (true, r.End),
        _ => (false, null)
    };
    /// <summary>With the same clock as the fields under it.</summary>
    static string Long(DateTimeOffset at) { var t = at.ToLocalTime().DateTime; return $"{When.Day(t)}, {CalendarTime.Clock24(t)}"; }
    public static string Statement(AutomaticReplies r, DateTimeOffset now) => r.Mode switch
    {
        AutoReplyMode.On => "Automatic replies are on until you turn them off.",
        AutoReplyMode.Scheduled when r.Start is { } start && r.End is { } end =>
            now < start ? $"Automatic replies are scheduled from {Long(start)} to {Long(end)}." :
            now < end ? $"Automatic replies are on until {Long(end)}." : $"The schedule ended {Long(end)}. No automatic replies are being sent.",
        _ => "Automatic replies are off."
    };
    /// <summary>Who hears from the mailbox. An empty text is never sent, which is worth saying before someone relies on it.</summary>
    public static string Reach(AutomaticReplies r, bool insideEmpty, bool outsideEmpty)
    {
        if (r.Mode == AutoReplyMode.Off) return "The texts below are kept for the next time you turn them on.";
        string inside = insideEmpty ? "People inside your organisation get no reply, because that text is empty." : "";
        string outside = r.Audience == ExternalAudience.None ? "People outside your organisation get no reply." : outsideEmpty ? "People outside your organisation get no reply, because that text is empty." :
            r.Audience == ExternalAudience.Contacts ? "Outside your organisation, only your contacts get a reply." : "People inside and outside your organisation get a reply.";
        if (insideEmpty && r.Audience == ExternalAudience.Everyone && !outsideEmpty) outside = "People outside do.";
        return (inside + " " + outside).Trim() + (insideEmpty && (outsideEmpty || r.Audience == ExternalAudience.None) ? "" : " Each sender gets one.");
    }
}

/// <summary>Sits in the main window's status bar and shows itself only while replies are going out.</summary>
sealed class AutoReplyIndicator : Decorator
{
    readonly MainWindow window; readonly Desk desk; readonly Button button;
    // A schedule starts and ends without any event, so the clock is watched as well.
    readonly DispatcherTimer minute = new() { Interval = TimeSpan.FromSeconds(30) };
    IMailProvider? watched; bool asking, again;
    public AutoReplyIndicator(MainWindow window)
    {
        this.window = window; desk = window.Desk; Visibility = Visibility.Collapsed; VerticalAlignment = VerticalAlignment.Center;
        var icon = Symbol(AutoReplyPage.Glyph, "Accent", Type.Caption); var text = LabelText("Automatic replies on", "Sub", Type.Caption); text.Margin = new(Space.X2, 0, 0, 0);
        button = Btn("Automatic replies on", Line(icon, text), () => Tools.AutomaticReplies(window)).Id("Status.AutomaticReplies"); button.Padding = new(Space.X2, 1, Space.X2, 1);
        Child = button;
        minute.Tick += (_, _) => Ask();
        Loaded += (_, _) => { desk.WorkspaceChanged -= Attach; desk.WorkspaceChanged += Attach; Attach(); minute.Start(); };
        Unloaded += (_, _) => { desk.WorkspaceChanged -= Attach; Detach(); minute.Stop(); };
    }
    void Detach() { if (watched != null) watched.Changed -= OnChanged; watched = null; }
    void Attach() { Detach(); if (desk.Connected) { watched = desk.Work.Provider; watched.Changed += OnChanged; } Ask(); }
    void OnChanged(string account) => Dispatcher.InvokeAsync(Ask, DispatcherPriority.Background);
    async void Ask()
    {
        if (asking) { again = true; return; }
        asking = true;
        try
        {
            do
            {
                again = false; var sentence = await Tools.ActiveAsync(desk);
                this.Show(sentence != null); button.ToolTip = sentence; button.Named(sentence ?? "Automatic replies on");
            } while (again);
        }
        finally { asking = false; }
    }
}
