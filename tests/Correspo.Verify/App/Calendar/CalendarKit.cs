using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>A window with only the reader in it, opened without taking the keyboard.</summary>
sealed class ReadingStage : FrameWindow
{
    public ReaderView Reader { get; }
    public ReadingStage(Desk desk, double width = 900, double height = 640) : base(desk, "Reading", width, height, 400, 300)
    {
        ShowActivated = false; WindowStartupLocation = WindowStartupLocation.Manual; Left = 40; Top = 40; Caption("Reading");
        Reader = new ReaderView(desk, this); Root.DockIn(new Border { Child = Reader }.Tint("Paper")); Closed += (_, _) => Reader.Dispose();
    }
    protected override void Restyle() => Reader?.Restyle();
    public MeetingBar Bar => World.All<MeetingBar>(Reader).FirstOrDefault() ?? throw new InvalidOperationException("There's no meeting bar");
    public async Task<MeetingBar> ShowAsync(MessageRow row)
    {
        if (!IsVisible) Show();
        await Reader.ShowAsync(row); await World.UntilAsync(() => World.All<MeetingBar>(Reader).Any(b => b.Looked), "the meeting bar"); await World.SettleAsync(150);
        return Bar;
    }
}

/// <summary>Somebody else at their own desk, on the same practice service.</summary>
sealed class Colleague : IAsyncDisposable
{
    public required Desk Desk { get; init; }
    public required string Account { get; init; }
    public ICalendar Calendar => (ICalendar)Desk.Work.Provider;
    public ReadingStage Stage { get; private set; } = null!;
    public static async Task<Colleague> SitAsync(Suite suite, World w, string account)
    {
        string root = suite.Folder("colleague"); var desk = new Desk(root, w.Clock); desk.Pref.Animations = false; desk.Pref.Theme = w.Desk.Pref.Theme; desk.Pref.Hours = w.Desk.Pref.Hours; Palette.Apply(desk.Pref); DayClock.Use(desk.Pref.Hours);
        // Without the service itself, closing this desk leaves the practice world running for the others.
        desk.Attach(await Task.Run(() => Workspace.OpenAsync(root, Workspace.Practice, null, w.Service.Connect(account), w.Clock, CancellationToken.None)));
        var c = new Colleague { Desk = desk, Account = account }; c.Stage = new ReadingStage(desk); return c;
    }
    public async ValueTask DisposeAsync() { Stage.Close(); await Desk.CloseAsync(); }
}

static class CalendarKit
{
    public const string Sam = "sam.haddad@northline.example", Nadia = "nadia.khoury@northline.example", Priya = "priya.raman@northline.example", Tom = "tom.ellery@northline.example", Dana = "dana.whitfield@cove.example", Gareth = "gareth.pugh@tarnwater.example";

    public static async Task<CalendarView> CalendarAsync(World w)
    {
        w.Main.Press(Key.D2, ModifierKeys.Control, MainWindow.PressFrom.List);
        await World.UntilAsync(() => World.All<CalendarView>(w.Main).Any(v => v.IsVisible), "the calendar"); var view = World.All<CalendarView>(w.Main).First(); await LoadedAsync(view); return view;
    }
    public static async Task LoadedAsync(CalendarView view) { await World.SettleAsync(180); await view.Loading; await World.SettleAsync(60); }
    public static async Task GoAsync(CalendarView view, DateTime day) { view.Go(day); await LoadedAsync(view); }

    /// <summary>The newest message of one account that fits, once the mailbox has fetched it.</summary>
    public static async Task<MessageRow> RowAsync(Desk desk, string account, string what, Func<MessageHeader, bool> fits)
    {
        var limit = DateTime.UtcNow.AddSeconds(20 * Suite.Patience);
        while (DateTime.UtcNow < limit)
        {
            await desk.Work.Mailbox.SyncAsync(CancellationToken.None);
            foreach (var folder in desk.Work.Mailbox.Folders.Where(f => f.Account == account))
            {
                var rows = (await desk.Work.Mailbox.ListAsync(ListScope.Folder(account, folder.Id), BoxFilter.All, CancellationToken.None)).Rows;
                if (rows.Where(r => fits(r.Header)).OrderByDescending(r => r.Header.Date).FirstOrDefault() is { } row) return row;
            }
            await Task.Delay(80);
        }
        throw new TimeoutException("No message: " + what);
    }
    /// <summary>Mail as it lies in somebody's mailbox, outside every client.</summary>
    public static int Mails(World w, string account, string subject, string? method = null, FolderKind folder = FolderKind.Inbox) => Texts(w, account, folder).Count(t => t.Contains("\nSubject: " + subject, StringComparison.Ordinal) && (method == null || t.Contains("method=" + method, StringComparison.OrdinalIgnoreCase)));
    static IEnumerable<string> Texts(World w, string account, FolderKind folder) => w.Service.Inspect(account).Where(i => i.Folder.Kind == folder).Select(i => "\n" + System.Text.Encoding.UTF8.GetString(i.Mime));

    /// <summary>Runs something that opens a modal form, fills the form in and lets it finish.</summary>
    public static async Task WithAsync<T>(Action open, Func<T, Task> fill) where T : Window
    {
        var opened = Application.Current.Dispatcher.InvokeAsync(open);
        await World.UntilAsync(() => Application.Current.Windows.OfType<T>().Any(d => d.IsLoaded), typeof(T).Name); var form = Application.Current.Windows.OfType<T>().First(d => d.IsLoaded);
        await World.SettleAsync(120); await fill(form); await World.UntilAsync(() => !form.IsVisible, "the form to close"); await opened;
    }
    public static void Press(Window form, string button) => World.Click(World.ById<Button>(form, "Dialog." + button));

    /// <summary>Clicks a button that opens a menu, then the item with this text.</summary>
    public static async Task ChooseAsync(Button at, string item)
    {
        World.Click(at); MenuItem? found = null;
        await World.UntilAsync(() => (found = PresentationSource.CurrentSources.OfType<PresentationSource>().Where(s => s.RootVisual != null).SelectMany(s => World.All<MenuItem>(s.RootVisual)).FirstOrDefault(m => m.Header as string == item)) != null, "the menu item " + item);
        var menu = (ContextMenu)ItemsControl.ItemsControlFromItemContainer(found!); World.Click(found!); menu.IsOpen = false; await World.SettleAsync(60);
    }
    public static Button Button(MeetingBar bar, string id) => World.ById<Button>(bar, "Meeting." + id);
    public static bool Has(MeetingBar bar, string id) => World.All<Button>(bar).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Meeting." + id);

    public static MeetingWindow? Editing(Desk desk) => desk.Windows.OfType<MeetingWindow>().LastOrDefault();
    public static async Task<MeetingWindow> EditorAsync(Desk desk, Action open)
    {
        var before = desk.Windows.ToList(); open();
        await World.UntilAsync(() => desk.Windows.OfType<MeetingWindow>().Except(before).OfType<MeetingWindow>().Any(m => m.Ready), "the event window"); return desk.Windows.OfType<MeetingWindow>().Except(before).OfType<MeetingWindow>().First();
    }
    public static void When(MeetingWindow m, DateTime start, DateTime end) { m.StartDay.SelectedDate = start.Date; m.StartTime.Take(start.ToString("HH:mm")); m.EndTime.Take(end.ToString("HH:mm")); }
    /// <summary>What a mouse does to something it is pressed on and let go over, as events of the mouse and not as a set property.</summary>
    public static void Tap(UIElement on)
    {
        foreach (var e in new[] { Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent, Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent }) on.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = e });
    }
    /// <summary>Types letter by letter into the field, over what is chosen in it.</summary>
    public static async Task TypeAsync(TextBox into, string text)
    {
        into.SelectAll();
        foreach (char c in text) into.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, into, c.ToString())) { RoutedEvent = TextCompositionManager.TextInputEvent });
        await World.SettleAsync(60);
    }
    public static async Task ClosedAsync(Desk desk, MeetingWindow m) { await World.UntilAsync(() => !desk.Windows.Contains(m), "the event window to close; it says " + string.Join(" ", World.All<TextBlock>(m.Bars).Select(t => t.Text))); await World.SettleAsync(80); }
    public static EventBlock Block(CalendarView view, string title, DateTime? day = null) => view.Pane.Shown.FirstOrDefault(b => b.Item.Event.Title == title && (day == null || b.Item.Start.Date == day.Value.Date)) ?? throw new InvalidOperationException($"No block “{title}” on {day:d}. There are: " + string.Join("; ", view.Pane.Shown.Select(b => b.Spoken)));
    public static DateTimeOffset At(DateTime wall, string zone) => CalendarTime.At(wall, CalendarTime.Zone(zone)!);
    public static DateTime NextMonday(DateTime from) => from.Date.AddDays(((int)DayOfWeek.Monday - (int)from.DayOfWeek + 7) % 7 is var n && n == 0 ? 7 : n);

    /// <summary>Drags on the hour grid through the same three steps the mouse uses.</summary>
    public static async Task DragAsync(CalendarView view, EventBlock? block, Point from, Point to)
    {
        view.Hours.Press(from, block); view.Hours.DragTo(new((from.X + to.X) / 2, (from.Y + to.Y) / 2)); view.Hours.DragTo(to); view.Hours.Release();
        await World.SettleAsync(60); await view.Working; await LoadedAsync(view);
    }
}
