using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>The words on the thin line over today's, yesterday's and older mail: where they stand, that the list knows exactly how high it is with them, and that nothing moves under the hand.</summary>
sealed class PartChecks : IChecks
{
    public string Area => "Today, yesterday, older";
    public int Minimum => 32;

    public async Task RunAsync(Suite s)
    {
        // Two in the afternoon, so that "a few hours ago" is today whenever this runs.
        var clock = new ShiftedClock(); clock.Advance(DateTime.Today.AddHours(14) - DateTime.Now);
        await using var w = await World.OpenAsync(s, "parts", prefs: p => (p.Theme, p.MarkRead) = ("Light", MarkRead.WhenLeaving), bulk: 400, clock: clock); var main = w.Main; await w.IndexedAsync(); var list = main.List;
        for (int i = 0; i < 2; i++) await w.DeliverAsync(Mail.Dana, Mail.Sam, "Of today " + i, "<p>Hello</p>");
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Count(r => r.Header.Subject.StartsWith("Of today", StringComparison.Ordinal)) == 2 && main.Rows.Count > 200, "the list"); await World.SettleAsync(500);
        DateTime Day(MessageItem r) => r.Header.Date.ToLocalTime().Date; var today = clock.GetUtcNow().ToLocalTime().Date; string Part(MessageItem r) => Day(r) >= today ? "Today" : Day(r) == today.AddDays(-1) ? "Yesterday" : "Older";

        // ---- Which rows have one ----
        void Right(string where)
        {
            var heads = main.Rows.Where(r => r.Head != null).ToList(); var firsts = main.Rows.GroupBy(Part).Select(g => (g.Key, First: g.First())).ToList();
            s.Equal(string.Join(", ", firsts.Select(f => f.Key + " " + main.Rows.IndexOf(f.First))), string.Join(", ", heads.Select(h => h.Head!.Text + " " + main.Rows.IndexOf(h))), where + ": each part begins with its word, over its newest email"); s.Check(list.Parts.SequenceEqual(heads.Select(h => main.Rows.IndexOf(h))), where + ": and the list knows where they are");
        }
        Right("Latest mail"); s.Check(main.Rows.Count(r => r.Head != null) >= 2 && main.Rows[0].Head is { Text: "Today", First: true }, "Today comes first"); s.Check(main.Rows[0].Spoken.StartsWith("Today", StringComparison.Ordinal), "a screen reader hears it with the row", main.Rows[0].Spoken);

        // ---- Where they stand ----
        await Places("Usual rows"); await World.ShotAsync(main, Path.Combine(s.Evidence, "parts-light.png"));
        int second = list.Parts[1]; list.ScrollTo(list.TopOf(second) - 200); await World.SettleAsync(200); await World.ShotAsync(main, Path.Combine(s.Evidence, "parts-light-second.png"));
        w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(400); await World.ShotAsync(main, Path.Combine(s.Evidence, "parts-dark-second.png")); list.ScrollTo(0); await World.ShotAsync(main, Path.Combine(s.Evidence, "parts-dark.png")); w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(300);

        // ---- It isn't part of the row ----
        var heading = Heading(second)!; list.ScrollTo(list.TopOf(second) - 100); await World.SettleAsync(150); heading = Heading(second)!; var spot = heading.TranslatePoint(new(heading.ActualWidth / 3, heading.ActualHeight / 2), list);
        var hit = list.InputHitTest(spot) as DependencyObject; s.Check(hit == null || UI.Ancestor<ListBoxItem>(hit) == null, "a press on the word presses no email", hit?.GetType().Name ?? "nothing");
        list.SelectedItem = main.Rows[second]; await World.SettleAsync(300); await World.ShotAsync(main, Path.Combine(s.Evidence, "parts-chosen.png"));

        // ---- With the keys ----
        list.SelectedItem = main.Rows[second - 1]; list.FocusRow(main.Rows[second - 1]); await World.SettleAsync(200); World.Key((UIElement)Keyboard.FocusedElement ?? list, Key.Down); await World.SettleAsync(200); s.Equal(second, list.SelectedIndex, "Down goes from the last email of one part to the first of the next");
        int step = 0; foreach (var key in new[] { Key.PageDown, Key.PageDown, Key.End, Key.PageUp, Key.Home })
        {
            World.Key(Row(list.SelectedIndex) ?? (UIElement)list, key); await World.SettleAsync(250); int at = list.SelectedIndex; var row = Row(at);
            s.Check(row != null && row.TranslatePoint(new(0, list.HeadOf(at)), list).Y >= -1 && row.TranslatePoint(new(0, row.ActualHeight), list).Y <= list.ActualHeight + 1, $"after {key} the chosen email is in full view (key {++step})", $"row {at}");
        }

        // ---- New mail while I read further down ----
        list.ScrollTo(list.TopOf(second + 30) + 17); await World.SettleAsync(200); var top = main.Rows[list.IndexAt(list.Offset)]; double was = Row(main.Rows.IndexOf(top))!.TranslatePoint(new(), list).Y;
        for (int i = 0; i < 3; i++) await w.DeliverAsync(Mail.Marcus, Mail.Sam, "Meanwhile " + i, "<p>Hello</p>"); await World.UntilAsync(() => main.Rows.Count(r => r.Header.Subject.StartsWith("Meanwhile", StringComparison.Ordinal)) == 3, "three more"); await World.SettleAsync(400);
        Near(was, Row(main.Rows.IndexOf(top))?.TranslatePoint(new(), list).Y ?? -999, 1.5, "new mail doesn't move what I am looking at"); Right("After new mail"); s.Check(main.Rows.Count(r => r.Head?.Text == "Today") == 1, "the word moved up to the newest email");

        // ---- Not while I am about to press one ----
        list.ScrollTo(0); await World.SettleAsync(300); var under = main.Rows[2]; main.Aiming = true; main.Nudge(); await w.DeliverAsync(Mail.Tom, Mail.Sam, "Under the hand", "<p>Hello</p>");
        for (int i = 0; i < 10; i++) { main.Nudge(); await Task.Delay(100); } s.Check(main.Rows[2] == under, "with the pointer moving over the top of the list, new mail waits"); s.Check(await World.SoonAsync(() => main.Rows.Any(r => r.Header.Subject == "Under the hand")), "and comes as soon as it rests");
        await w.DeliverAsync(Mail.Tom, Mail.Sam, "Never still", "<p>Hello</p>"); var since = DateTime.UtcNow; while (!main.Rows.Any(r => r.Header.Subject == "Never still") && DateTime.UtcNow - since < TimeSpan.FromSeconds(8)) { main.Nudge(); await Task.Delay(60); } s.Check(DateTime.UtcNow - since < TimeSpan.FromSeconds(6), "a pointer that never rests holds it for a few seconds only", $"{(DateTime.UtcNow - since).TotalSeconds:0.0} s"); main.Aiming = false;

        // ---- Compact rows, and larger text ----
        w.Desk.Pref.Compact = true; w.Desk.Restyle(); await World.SettleAsync(500); Right("Compact rows"); await Places("Compact rows"); list.ScrollTo(list.TopOf(list.Parts[1]) - 120); await World.ShotAsync(main, Path.Combine(s.Evidence, "parts-compact.png")); w.Desk.Pref.Compact = false; w.Desk.Restyle(); await World.SettleAsync(500); await Places("And back");

        // ---- Lists with one part ----
        var old = (await w.Desk.Work.Mailbox.SubjectsAsync(SubjectOrder.LatestActivity, default)).Where(f => f.Count > 1).Last(); await main.NavigateAsync(new Place(ListScope.Subject(old.Id))); await World.UntilAsync(() => main.Place.Scope.Id == old.Id && main.Rows.Count > 0 && main.Rows.All(r => r.Row.SubjectId == old.Id), "an old subject"); await World.SettleAsync(200);
        s.Check(main.Rows.All(r => Part(r) == "Older"), "a subject that rests"); s.Check(main.Rows.All(r => r.Head == null) && list.Parts.Count == 0, "where everything is older, no word says so");

        // ---- Midnight ----
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Count > 200, "the list"); clock.Advance(TimeSpan.FromDays(1)); main.Turned(); today = today.AddDays(1);
        s.Check(await World.SoonAsync(() => main.Rows[0].Head?.Text == "Yesterday"), "after midnight, what was today is yesterday", main.Rows[0].Head?.Text ?? "nothing"); Right("After midnight");

        // ---- Read is what I have read ----
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(200); await w.DeliverAsync(Mail.Priya, Mail.Sam, "Nobody looked", "<p>Hello</p>"); await w.DeliverAsync(Mail.Priya, Mail.Sam, "Shown by itself", "<p>Hello</p>"); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Shown by itself"), "it");
        MessageItem By(string subject) => main.Rows.First(r => r.Header.Subject == subject); async Task Alone(string subject) { list.UnselectAll(); main.Rows.First(); await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.SettleAsync(200); await main.NavigateAsync(new Place(ListScope.Latest, Selected: null)); await World.UntilAsync(() => main.Reader.Row?.Header.Subject == subject && main.Reader.Body.Shown == main.Reader.Row.Key, subject + " to open by itself"); }
        await Alone("Shown by itself"); await main.OpenAsync(By("Nobody looked")); await World.SettleAsync(700); s.Check(By("Shown by itself").Header.Unread, "an email that opened by itself and that I left at once is still unread");
        await main.OpenAsync(By("Shown by itself")); await World.SettleAsync(200); s.Check(await World.SoonAsync(() => !By("Nobody looked").Header.Unread), "one that I chose is read when I go on"); await main.OpenAsync(By("Nobody looked")); s.Check(await World.SoonAsync(() => !By("Shown by itself").Header.Unread), "and so is the other, now that I chose it");
        await w.DeliverAsync(Mail.Priya, Mail.Sam, "Looked at in peace", "<p>Hello</p>"); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Looked at in peace"), "it"); await Alone("Looked at in peace"); await World.SettleAsync(3300); await main.OpenAsync(By("Nobody looked")); s.Check(await World.SoonAsync(() => !By("Looked at in peace").Header.Unread), "one that opened by itself and lay there for three seconds counts as read");
        // For a moment after an email is chosen, the one before is still on screen. If the list is brought up to date just then, it has to know that the new one is on its way already.
        await w.DeliverAsync(Mail.Priya, Mail.Sam, "On its way", "<p>Hello</p>"); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "On its way"), "it"); await World.SettleAsync(400); var way = By("On its way"); w.Service.Faults.DelayContent(way.Key.Id, TimeSpan.FromMilliseconds(600));
        main.List.SelectedItem = way; bool knows = main.Reader.Coming(way.Key) && main.Reader.Row?.Key != way.Key; main.Reader.Update(way.Row with { Header = way.Header with { Subject = "On its way, changed" } }); await World.UntilAsync(() => main.Reader.Row?.Key == way.Key, "its header"); string says = main.Reader.Row!.Header.Subject; await World.UntilAsync(() => main.Reader.Body.Shown == way.Key, "it");
        s.Check(knows && says == "On its way, changed" && !main.Reader.Coming(way.Key), "an email that is on its way is known as such, and what changes about it meanwhile isn't lost", $"{knows}, {says}");
        await w.DeliverAsync(Mail.Priya, Mail.Sam, "Clicked on", "<p>Hello</p>"); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Clicked on"), "it"); await Alone("Clicked on"); main.Click(By("Clicked on")); await main.OpenAsync(By("Nobody looked")); s.Check(await World.SoonAsync(() => !By("Clicked on").Header.Unread), "and so does one that opened by itself as soon as I click on it");

        void Near(double wanted, double got, double by, string what) => s.Check(Math.Abs(wanted - got) <= by, what, $"{got:0.#} for {wanted:0.#}");
        FrameworkElement? Row(int i) { list.UpdateLayout(); return list.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement; }
        RowHeading? Heading(int i) => Row(i) is { } r ? World.All<RowHeading>(r).FirstOrDefault(h => h.IsVisible) : null;
        async Task Places(string how)
        {
            // Straight to a far row first: the list has not met the rows between.
            var off = new List<string>(); foreach (int i in new[] { main.Rows.Count - 40, list.Parts[1], list.Parts[1] + 1, 0, 1, list.Parts[^1], list.Parts[^1] + 25, main.Rows.Count / 2 })
            {
                string Reckoned() => $"{list.TopOf(i):0.##} with rows of {list.Pitch:0.###} and headings of {string.Join("/", list.Parts.Where(p => p < i).Select(p => $"{list.HeadOf(p):0.##}"))}, the whole {list.Scroll!.ExtentHeight:0.##}";
                list.UpdateLayout(); string first = Reckoned(); list.ScrollToRow(i); string then = Reckoned(); await World.SettleAsync(60); double y = Row(i)?.TranslatePoint(new(), list).Y ?? -999; if (Math.Abs(y) > 1.5) off.Add($"row {i} at {y:0.#}: offset {list.Offset:0.##}, reckoned {first}; then {then}; now {Reckoned()}"); if (list.IndexAt(list.Offset + 1) != i) off.Add($"row {i} is taken for {list.IndexAt(list.Offset + 1)}");
            }
            s.Check(off.Count == 0, how + ": every row lies where the list thinks it does", string.Join("; ", off)); Near(list.TopOf(main.Rows.Count), list.Scroll!.ExtentHeight, 2, how + ": and its whole length is right");
            list.ScrollTo(0); await World.SettleAsync(100); var h = Heading(0); s.Check(h is { IsHitTestVisible: false } && Math.Abs(h.ActualHeight - list.HeadOf(0)) < 1, how + ": the word takes the room that was kept for it", $"{h?.ActualHeight} of {list.HeadOf(0)}");
            var circle = World.All<FrameworkElement>(Row(0)!).FirstOrDefault(e => e.GetType().Name.Contains("Face", StringComparison.Ordinal) && e.IsVisible && e.ActualWidth > 20); if (circle != null && h != null) Near(circle.TranslatePoint(new(), list).X, World.All<TextBlock>(h).First().TranslatePoint(new(), list).X, 1.5, how + ": and begins where the circles begin");
        }
    }
}
