using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Correspo.Shell;
using Microsoft.Win32;

namespace Correspo.Verify;

/// <summary>When new mail is announced and when it is quiet, the number on the taskbar, and Correspo on Windows' list of mail apps.</summary>
sealed class NoticeChecks : IChecks
{
    public string Area => "Notifications and mail app";
    public int Minimum => 48;
    public int Order => 47;

    public async Task RunAsync(Suite suite)
    {
        World.Prepare(); Rules(suite); Listed(suite); MailNotice.State = () => 5; var sounds = 0; Notices.Sounded = () => sounds++;
        try
        {
            await using (var w = await World.OpenAsync(suite, "notices", prefs: p => { p.Theme = "Light"; p.Notifications = true; })) { await w.IndexedAsync(); await CountAsync(suite, w); await ComesAsync(suite, w, () => sounds); await SleptAsync(suite, w); }
            await PageAsync(suite);
        }
        finally { MailNotice.State = null; Notices.Sounded = null; MailApp.Root = null; MailApp.Opened = null; }
        suite.Check(World.Unhandled.Count == 0, "no unhandled errors", string.Join("\n", World.Unhandled.Take(3)));
    }

    static void Rules(Suite suite)
    {
        // A Tuesday.
        static DateTimeOffset At(int hour, int minute = 0, int day = 10) => new(2026, 3, day, hour, minute, 0, TimeSpan.FromHours(4)); var night = new Settings { QuietHours = true };
        foreach (var (hour, minute, want) in new[] { (17, 59, false), (18, 0, true), (23, 59, true), (0, 0, true), (7, 59, true), (8, 0, false), (12, 0, false) }) suite.Equal(want ? "hours" : null, Notices.Quiet(night, At(hour, minute), false), $"From 18:00 to 08:00 it is {(want ? "quiet" : "not quiet")} at {hour:00}:{minute:00}");
        var noon = new Settings { QuietHours = true, QuietFrom = "12:00", QuietTo = "13:30" }; suite.Check(Notices.Quiet(noon, At(11, 59), false) == null && Notices.Quiet(noon, At(12), false) != null && Notices.Quiet(noon, At(13, 29), false) != null && Notices.Quiet(noon, At(13, 30), false) == null, "Hours within one day begin and end on the minute");
        suite.Check(Notices.Quiet(new() { QuietHours = true, QuietFrom = "09:00", QuietTo = "09:00" }, At(3), false) == "hours", "The same time twice is the whole day"); suite.Check(Notices.Quiet(new() { QuietFrom = "00:00", QuietTo = "23:59" }, At(3), false) == null, "Hours that are switched off do nothing");
        suite.Check(Notices.Quiet(new() { QuietHours = true, QuietFrom = "25:99", QuietTo = "" }, At(20), false) == "hours" && Notices.Quiet(new() { QuietHours = true, QuietFrom = "25:99", QuietTo = "" }, At(12), false) == null, "Times that are no times count as 18:00 and 08:00");
        suite.Check(Notices.Quiet(new() { QuietDays = [DayOfWeek.Tuesday] }, At(12), false) == "day" && Notices.Quiet(new() { QuietDays = [DayOfWeek.Tuesday] }, At(0, 0, 11), false) == null, "A quiet day lasts until midnight");
        suite.Check(Notices.Quiet(new() { QuietMeetings = true }, At(12), true) == "meeting" && Notices.Quiet(new() { QuietMeetings = true }, At(12), false) == null && Notices.Quiet(new(), At(12), true) == null, "A meeting makes it quiet only for whoever asked for that");
        var pause = new Settings { PausedUntil = At(12, 30) }; suite.Check(Notices.Quiet(pause, At(12, 29), false) == "paused" && Notices.Quiet(pause, At(12, 30), false) == null, "A pause ends by itself");
        suite.Equal($"{At(8, 0, 11)} {At(6, 30, 11)}", $"{Notices.Morning(new(), At(16))} {Notices.Morning(new() { QuietHours = true, QuietTo = "06:30" }, At(16))}", "Until tomorrow means eight, or the end of the quiet hours");
        static DrawingImage Drawn(bool unread) => (DrawingImage)Notices.Dot(unread); static Color Of(bool unread) => ((SolidColorBrush)((GeometryDrawing)Drawn(unread).Drawing).Brush).Color;
        suite.Check(new[] { true, false }.All(u => Drawn(u) is { IsFrozen: true, Drawing: GeometryDrawing { Geometry: EllipseGeometry } }), "The circle on the taskbar button is a circle and nothing else"); suite.Check(Of(true) is { R: > 180, G: < 80, B: < 80 } && Of(false) != Of(true), "It is red while there is unread mail, and new mail alone has another colour");
    }

    static void Listed(Suite suite)
    {
        const string corner = @"Software\Correspo checks app"; var wrong = new List<string>(); void Record(Exception e) => wrong.Add(e.Message); string? Of(string key, string? name = null) { using var k = Registry.CurrentUser.OpenSubKey(corner + key); return k?.GetValue(name) as string; }
        static string Real() { using var k = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications"); return k?.GetValue("Correspo") + "|" + Registry.GetValue(@"HKEY_CURRENT_USER\Software\Classes\Correspo.Mailto\shell\open\command", "", ""); }
        try
        {
            MailApp.Root = null; suite.Check(!MailApp.Listed, "A copy that was never put on the list isn't on it"); string real = Real(); MailApp.Put(Record); suite.Check(Real() == real, "The checks leave the list of this PC alone"); MailApp.Root = corner; MailApp.Follow(Record); suite.Check(!MailApp.Listed && Of(@"\RegisteredApplications", "Correspo") == null, "Starting Correspo doesn't put it there");
            using (var other = Registry.CurrentUser.CreateSubKey(corner + @"\RegisteredApplications")) other.SetValue("Another app", "stays"); using (var other = Registry.CurrentUser.CreateSubKey(corner + @"\Classes\.eml\OpenWithProgids")) other.SetValue("Another.Email", "");
            MailApp.Put(Record); MailApp.Put(Record); string me = Environment.ProcessPath!; suite.Check(MailApp.Listed, "The button puts it there"); suite.Equal(@"Software\Correspo\Capabilities", Of(@"\RegisteredApplications", "Correspo"), "with the place where Windows reads the rest");
            suite.Equal($"Correspo.Mailto Correspo.Email", $"{Of(@"\Correspo\Capabilities\UrlAssociations", "mailto")} {Of(@"\Correspo\Capabilities\FileAssociations", ".eml")}", "It can open email links and saved emails");
            suite.Equal($"\"{me}\" --mailto \"%1\" | \"{me}\" \"%1\"", $"{Of(@"\Classes\Correspo.Mailto\shell\open\command")} | {Of(@"\Classes\Correspo.Email\shell\open\command")}", "and starts with each of them"); suite.Check(Of(@"\Classes\Correspo.Mailto", "URL Protocol") == "" && Of(@"\Classes\mailto") == null && Of(@"\Classes\.eml") == null, "What opens them now isn't changed by that");
            using (var k = Registry.CurrentUser.CreateSubKey(corner + @"\Classes\Correspo.Mailto\shell\open\command")) k.SetValue(null, "\"C:\\Old\\Correspo.exe\" --mailto \"%1\""); MailApp.Follow(Record); suite.Check(Of(@"\Classes\Correspo.Mailto\shell\open\command")!.Contains(me), "A Correspo that was moved points the list to where it is now");
            var usual = Updates.Again;
            try
            {
                Updates.Again = ["--profile", @"C:\Correspo to test\Data"]; string before = Of(@"\Classes\Correspo.Mailto\shell\open\command")!; MailApp.Follow(Record); suite.Equal(before, Of(@"\Classes\Correspo.Mailto\shell\open\command"), "A copy with data of its own doesn't take the list over when it starts");
                MailApp.Put(Record); var clicked = StartOptions.Parse(SavedFileChecks.Split(Of(@"\Classes\Correspo.Mailto\shell\open\command")!.Replace("%1", "mailto:layla@northline.example?subject=A%20word"))[1..]); var saved = StartOptions.Parse(SavedFileChecks.Split(Of(@"\Classes\Correspo.Email\shell\open\command")!.Replace("%1", @"C:\Mail\A letter.eml"))[1..]);
                suite.Equal(@"C:\Correspo to test\Data mailto:layla@northline.example?subject=A%20word | C:\Correspo to test\Data C:\Mail\A letter.eml", $"{clicked.Profile} {clicked.MailTo} | {saved.Profile} {saved.File}", "Put there by its button, email links and saved emails open in its own data");
            }
            finally { Updates.Again = usual; }
            MailApp.Follow(Record); suite.Equal($"\"{me}\" --mailto \"%1\"", Of(@"\Classes\Correspo.Mailto\shell\open\command"), "The usual Correspo takes the list back when it starts");
            MailApp.Remove(Record); suite.Check(!MailApp.Listed && Of(@"\Classes\Correspo.Mailto") == null && Of(@"\Classes\Correspo.Email") == null && Registry.CurrentUser.OpenSubKey(corner + @"\Correspo") == null, "Removing Correspo from the PC leaves nothing of it there"); suite.Check(Of(@"\RegisteredApplications", "Another app") == "stays" && Of(@"\Classes\.eml\OpenWithProgids", "Another.Email") == "", "and everything of other apps");
            MailApp.Remove(Record); suite.Equal(0, wrong.Count, "Taking away what isn't there is no problem");
        }
        finally { MailApp.Root = null; Registry.CurrentUser.DeleteSubKeyTree(corner, false); }
        var link = StartOptions.Parse(["--mailto", "mailto:dana@cove.example?subject=Hello"]); suite.Check(link.MailTo?.ToString().Contains("dana@cove.example", StringComparison.Ordinal) == true, "A link that Windows hands over begins an email");
    }

    static async Task<int> UnreadAsync(World w) => (await w.Desk.Work.Mailbox.ListAsync(new ListScope(ScopeKind.Unread), BoxFilter.All, default)).Rows.Count(m => m.Header.Unread);
    static async Task CountAsync(Suite suite, World w)
    {
        var main = w.Main; string Says() => main.TaskbarItemInfo?.Description ?? ""; int n = await UnreadAsync(w); await World.UntilAsync(() => Says() == $"{n:N0} unread", "the number on the taskbar"); suite.Check(n > 0 && main.TaskbarItemInfo!.Overlay != null, "The taskbar button shows how many emails are unread", Says());
        await w.DeliverAsync(Mail.Dana, Mail.Sam, "One more to count", "<p>x</p>"); await World.UntilAsync(() => Says() == $"{n + 1:N0} unread", "one more"); suite.Check(true, "New mail is counted"); MailNotice.Current(w.Desk)?.Close();
        var row = (await w.Desk.Work.Mailbox.ListAsync(new ListScope(ScopeKind.Unread), BoxFilter.All, default)).Rows.First(r => r.Header.Subject == "One more to count"); await w.Desk.SetUnreadAsync([row], false); await World.UntilAsync(() => Says() == $"{n:N0} unread", "one less"); suite.Check(true, "and so is mail that was read");
        var off = w.Desk.Pref.Clone(); off.UnreadDot = false; w.Desk.ApplyPreferences(off); await World.UntilAsync(() => main.TaskbarItemInfo!.Overlay == null, "no number"); suite.Check(Says() == "", "Switched off, the number goes at once");
        await w.DeliverAsync(Mail.Dana, Mail.Sam, "Only a dot", "<p>x</p>"); await World.UntilAsync(() => main.TaskbarItemInfo!.Overlay != null, "the dot"); suite.Check(Says() == "", "and new mail puts a dot there instead"); MailNotice.Current(w.Desk)?.Close();
        var on = w.Desk.Pref.Clone(); on.UnreadDot = true; w.Desk.ApplyPreferences(on); int now = await UnreadAsync(w); await World.UntilAsync(() => Says() == $"{now:N0} unread", "the number again"); suite.Check(true, "Switched on, it comes back at once");
    }

    static async Task ComesAsync(Suite suite, World w, Func<int> sounds)
    {
        MailNotice? Now() => MailNotice.Current(w.Desk); var pref = w.Desk.Pref; int n = 0; string Said() => string.Join("|", World.All<TextBlock>(Now()!).Where(t => t.IsVisible).Select(t => t.Text));
        // One that has to come is waited for. One that must not come is given a second to be wrong.
        async Task ComesNow() { await Shown(); if (Now() is not { IsLoaded: true }) await World.UntilAsync(() => Now() is { IsLoaded: true }, "the notice"); }
        async Task<bool> Shown(string from = Mail.Dana) { Now()?.Close(); await World.SettleAsync(60); string subject = $"Notice {++n}"; await w.DeliverAsync(from, Mail.Sam, subject, "<p>How it begins</p>"); await World.UntilAsync(() => w.Main.TaskbarItemInfo?.Description is { Length: > 0 } && w.Received(Mail.Sam, subject).Any(), "the email"); for (int i = 0; i < 40 && Now() is not { IsLoaded: true }; i++) await World.SettleAsync(30); return Now() != null; }
        suite.Check(await Shown() && Said().Contains("How it begins"), "New mail is announced with its text"); suite.Equal(0, sounds(), "without a sound until somebody wants one"); w.Desk.Pref.NoticeSound = true; await ComesNow(); suite.Equal(1, sounds(), "With the sound switched on it is heard once");
        w.Desk.Pref.NoticeText = false; await ComesNow(); suite.Check(Said().Contains($"Notice {n}") && !Said().Contains("How it begins"), "The text stays away when it isn't wanted", Said()); await World.ShotAsync(Now()!, Path.Combine(suite.Evidence, "notice-no-text.png")); w.Desk.Pref.NoticeText = true;
        var time = w.Desk.Work.Now; w.Desk.Pref.QuietHours = true; w.Desk.Pref.QuietFrom = time.AddMinutes(-60).ToString("HH:mm"); w.Desk.Pref.QuietTo = time.AddMinutes(60).ToString("HH:mm"); int before = sounds(), had = await UnreadAsync(w); suite.Check(!await Shown() && sounds() == before, "In the quiet hours nothing comes up and nothing is heard"); suite.Equal(had + 1, await UnreadAsync(w), "and the email is there all the same"); w.Desk.Pref.QuietHours = false;
        w.Desk.Pref.QuietDays = [time.DayOfWeek]; suite.Check(!await Shown(), "nor on a quiet day"); w.Desk.Pref.QuietDays = [];
        w.Desk.Pref.NoticeFrom = NoticeFrom.Known; suite.Check(await Shown() && !await Shown(Mail.Reports), "With people I have written to, a newsletter is not announced"); w.Desk.Pref.NoticeFrom = NoticeFrom.Everyone;
        var direct = (await w.Desk.Work.Mailbox.ListAsync(new ListScope(ScopeKind.Latest), BoxFilter.All, default)).Rows.First(r => r.Header.Subject == "Notice 1").Header; var copy = direct with { To = [new("Dana", Mail.Dana)], Cc = [new("Sam", Mail.Sam)] }; w.Desk.Pref.NoticeFrom = NoticeFrom.Direct;
        suite.Equal(1, (await Notices.WantedAsync(w.Desk, [direct, copy])).Count, "With mail sent to me, a copy is not announced"); w.Desk.Pref.NoticeFrom = NoticeFrom.Everyone; w.Desk.Pref.QuietAccounts = [direct.Key.Account]; suite.Equal(0, (await Notices.WantedAsync(w.Desk, [direct])).Count, "An account can be left out"); w.Desk.Pref.QuietAccounts = ["another"]; suite.Equal(1, (await Notices.WantedAsync(w.Desk, [direct])).Count, "and the others are still heard"); w.Desk.Pref.QuietAccounts = [];

        // The bell on the notice.
        await ComesNow(); World.Click(World.ById<Button>(Now()!, "Notice.Quiet")); await World.UntilAsync(() => World.Menus().Count > 0, "the menu of the bell"); var menu = World.Menus().Last(); suite.Equal("Quiet for an hour | Quiet until tomorrow | Notification settings…", string.Join(" | ", menu.Items.OfType<MenuItem>().Select(i => i.Header)), "The bell on a notice offers a pause"); World.Click(menu.Items.OfType<MenuItem>().First()); menu.IsOpen = false; await World.SettleAsync(150);
        suite.Check(Now() == null && w.Desk.Pref.PausedUntil is { } until && Math.Abs((until - w.Desk.Work.Now).TotalMinutes - 60) < 1, "An hour's pause takes the notice away"); suite.Check(!await Shown(), "and the next ones too"); suite.Check(Settings.Load(w.Settings()).PausedUntil != null, "It outlasts a restart"); Notices.Pause(w.Desk, null); suite.Check(await Shown(), "Resume ends it");

        // Meetings.
        w.Desk.Pref.QuietMeetings = true; var book = CalendarBook.For(w.Desk); var utc = book.Work.Clock.GetUtcNow(); CalendarEvent Plan(BusyStatus busy) => new() { Account = Mail.Sam, Id = "", Uid = "", Title = "Meeting now", Start = utc.AddMinutes(-10), End = utc.AddMinutes(20), TimeZone = "Asia/Dubai", ShowAs = busy };
        foreach (var e in await book.Provider!.EventsAsync(Mail.Sam, utc.AddMinutes(-1), utc.AddMinutes(1), default)) await book.Provider.CancelEventAsync(Mail.Sam, e.Id, null, SeriesScope.WholeSeries, false, null, default);
        await book.Provider.SaveEventAsync(Plan(BusyStatus.Free), SeriesScope.WholeSeries, false, default); await World.SettleAsync(500); await book.Reminders.CheckAsync(); suite.Check(!book.Reminders.Meeting(utc) && await Shown(), "An event during which I am free changes nothing");
        await book.Provider.SaveEventAsync(Plan(BusyStatus.Busy), SeriesScope.WholeSeries, false, default); await World.SettleAsync(500); await book.Reminders.CheckAsync(); suite.Check(book.Reminders.Meeting(utc) && !await Shown(), "During a meeting it is quiet"); suite.Check(!book.Reminders.Meeting(utc.AddMinutes(20)), "until the meeting ends"); w.Desk.Pref.QuietMeetings = false; Now()?.Close();
    }

    /// <summary>"The laptop sleeps for an hour, wakes and fetches six emails." Nobody heard of them, and of more than twenty at once neither.</summary>
    static async Task SleptAsync(Suite suite, World w)
    {
        var main = w.Main; var pref = w.Desk.Pref; pref.QuietMeetings = false; pref.QuietAccounts = []; pref.NoticeFrom = NoticeFrom.Everyone; pref.NoticeText = true; var work = w.Desk.Work;
        MailNotice? Now() => MailNotice.Current(w.Desk); string Said() => Now() is { } n ? string.Join("|", World.All<TextBlock>(n).Where(t => t.IsVisible).Select(t => t.Text)) : ""; int round = 0;
        async Task Written(int many)
        {
            await using var sender = w.Service.Connect(Mail.Dana); round++;
            for (int i = 1; i <= many; i++)
            {
                var id = Guid.NewGuid().ToString("N") + "@checks.example"; var person = new MailAddress("Dana", Mail.Dana); var message = new OutgoingMessage { From = person, To = [new("", Mail.Sam)], Subject = $"While away {round}.{i}", Html = "<p>x</p>", InternetMessageId = id, Date = w.Clock.GetUtcNow() };
                await sender.SubmitAsync(new(Mail.Dana, id, person, message.To, [], [], work.Formats.Encode(message), id), default);
            }
        }
        async Task Asleep(int many, TimeSpan then) { Now()?.Close(); await World.SettleAsync(200); w.Service.Faults.DenyMailbox(Mail.Sam); await Written(many); w.Clock.Advance(then); w.Service.Faults.AllowMailbox(Mail.Sam); await work.Mailbox.SyncAsync(default); await World.UntilAsync(() => w.Received(Mail.Sam, $"While away {round}.{many}").Any(), "the mail", 20); await World.SettleAsync(1200); }
        await Asleep(6, TimeSpan.FromHours(1.5)); suite.Check(Said().Contains("6 new messages", StringComparison.Ordinal), "Mail that came while the PC slept is announced when it wakes up", Said());
        await Asleep(27, TimeSpan.FromHours(9)); suite.Check(Said().Contains("27 new messages", StringComparison.Ordinal) && Said().Contains("And 24 more", StringComparison.Ordinal), "however many there are: in one notice, with the last three", Said()); await World.ShotAsync(Now()!, Path.Combine(suite.Evidence, "notice-after-the-night.png"));

        // Locked: a notice now would be gone before anybody sees it.
        Now()?.Close(); MailNotice.State = () => 1; await Written(3); await work.Mailbox.SyncAsync(default); await World.UntilAsync(() => w.Received(Mail.Sam, $"While away {round}.3").Any(), "the mail"); await World.SettleAsync(900); suite.Check(Now() == null, "While the PC is locked no notice comes up");
        var one = (await work.Mailbox.ListAsync(new ListScope(ScopeKind.Unread), BoxFilter.All, default)).Rows.First(r => r.Header.Subject == $"While away {round}.1"); await w.Desk.SetUnreadAsync([one], false); await World.SettleAsync(300);
        MailNotice.State = () => 5; await main.BackAsync(); await World.SettleAsync(300); suite.Check(Said().Contains("2 new messages", StringComparison.Ordinal) && !Said().Contains($"{round}.1", StringComparison.Ordinal), "It comes when somebody is back, with what is still unread", Said()); Now()?.Close(); await main.BackAsync(); await World.SettleAsync(200); suite.Check(Now() == null, "and only once");

        // A screen saver ends without telling anybody. Correspo looks by itself.
        MainWindow.LookAgain = TimeSpan.FromSeconds(1); MailNotice.State = () => 1; await Written(1); await work.Mailbox.SyncAsync(default); await World.UntilAsync(() => w.Received(Mail.Sam, $"While away {round}.1").Any(), "the mail"); await World.SettleAsync(1600); bool still = Now() == null;
        MailNotice.State = () => 5; suite.Check(still && await World.SoonAsync(() => Said().Contains($"While away {round}.1", StringComparison.Ordinal), 6), "It also comes when nothing says that somebody is back, as after a screen saver", $"quiet before {still}, says “{Said()}”"); Now()?.Close();

        // An old email that is moved has a new key, and is no news.
        var old = (await work.Mailbox.ListAsync(ListScope.Latest, BoxFilter.Inbox, default)).Rows.Last(r => r.Header is { Unread: true, Outgoing: false } h && !h.Subject.StartsWith("While", StringComparison.Ordinal)); var archive = work.Folder(old.Key.Account, FolderKind.Archive)!; var inbox = work.Folder(old.Key.Account, FolderKind.Inbox)!;
        await w.Desk.MoveAsync([old], archive); await World.SettleAsync(900); await w.Desk.UndoAsync(); await World.SettleAsync(900); suite.Check(Now() == null, "An old email that is moved about isn't announced", Said());
        foreach (var h in new[] { "Saved a file" }) { w.Desk.Say(h, "Open", () => { }); await Written(1); await work.Mailbox.SyncAsync(default); await World.UntilAsync(() => w.Received(Mail.Sam, $"While away {round}.1").Any(), "the mail"); await World.SettleAsync(900); suite.Check(main.StatusText == h && Now() != null, "News of mail doesn't take away what can still be answered in the line below", main.StatusText); Now()?.Close(); }
    }

    static async Task PageAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "notices-page", prefs: p => { p.Theme = "Light"; p.Notifications = true; }); await w.IndexedAsync(); var p = await w.OpenPreferencesAsync(Preferences.Notices); bool Can(string id) => World.ById<Control>(p, id).IsEnabled;
        var parts = new[] { "Notices.From", "Notices.Text", "Notices.Sound", "Notices.QuietHours", "Notices.Meetings", "Notices.Day.Friday" }; suite.Check(parts.All(Can) && Can("Notices.Count") && !Can("Notices.QuietFrom"), "The page has everything about new mail together, and times wait for their switch"); PreferencesDriver.Pick(p, "Notices.Mail"); suite.Check(!parts.Any(Can) && Can("Notices.Count"), "Without notices their choices are grey"); PreferencesDriver.Pick(p, "Notices.Mail");
        PreferencesDriver.Pick(p, "Notices.QuietHours"); suite.Check(Can("Notices.QuietFrom"), "The switch frees the times"); var to = World.ById<ComboBox>(p, "Notices.QuietTo"); to.SelectedItem = to.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == "06:30"); PreferencesDriver.Pick(p, "Notices.Day.Friday"); PreferencesDriver.Pick(p, "Notices.Meetings"); PreferencesDriver.Pick(p, "Notices.Sound"); PreferencesDriver.Pick(p, "Notices.Remind"); PreferencesDriver.Choose(p, "Notices.From", "People I have written to");
        World.Click(World.ById<Button>(p, "Notices.Pause")); await World.UntilAsync(() => World.Menus().Count > 0, "the pause menu"); World.Click(World.Menus().Last().Items.OfType<MenuItem>().First()); foreach (var m in World.Menus()) m.IsOpen = false; suite.Equal("Resume", World.ById<Button>(p, "Notices.Pause").Content, "A pause can be ended where it was begun");
        suite.Check(w.Desk.Pref is { QuietHours: false, PausedUntil: null } && CalendarBook.For(w.Desk).State.Remind, "Nothing counts before Save"); await p.PageAsync("Reading"); PreferencesDriver.Choose(p, "Reading.NameDate", "Your own…"); await World.SettleAsync(60); var own = World.ById<TextBox>(p, "Reading.NameOwn"); own.Text = "dd-MM-yy"; string sample = World.ById<TextBlock>(p, "Reading.NameSample").Text; own.Text = "dd/MM"; suite.Check(sample == $"{w.Desk.Clock.GetLocalNow():dd-MM-yy} Harbour plan - Nora Haddad.pdf" && World.ById<TextBlock>(p, "Reading.NameSample").Text == sample, "The example shows the date as it will be, and a date that can't be in a name isn't taken", sample);
        PreferencesDriver.Choose(p, "Reading.NamePlace", "After the name"); await p.CloseAsync("Save"); await World.SettleAsync(100); var s = Settings.Load(w.Settings());
        suite.Check(s is { QuietHours: true, QuietFrom: "18:00", QuietTo: "06:30", QuietMeetings: true, NoticeSound: true, NoticeFrom: NoticeFrom.Known, PausedUntil: not null, NameDate: "dd-MM-yy", NameDateLast: true } && s.QuietDays.SequenceEqual([DayOfWeek.Friday]), "Save keeps every choice"); suite.Check(!CalendarBook.For(w.Desk).State.Remind, "and the reminders with the calendar");
        string? page = null; MailApp.Opened = x => page = x; const string corner = @"Software\Correspo checks app two"; try { MailApp.Root = corner; p = await w.OpenPreferencesAsync(Preferences.Accounts); World.Click(World.ById<Button>(p, "Accounts.Default")); suite.Check(MailApp.Listed && page == "ms-settings:defaultapps?registeredAppUser=Correspo", "The button in Accounts puts Correspo on the list and opens Windows' page for it", page); p.Close(); } finally { MailApp.Root = null; Registry.CurrentUser.DeleteSubKeyTree(corner, false); }
    }
}
