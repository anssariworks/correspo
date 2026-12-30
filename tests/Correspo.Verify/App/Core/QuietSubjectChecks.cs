using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;

namespace Correspo.Verify.App;

/// <summary>Subjects without mail for half a year stand together in one row at the end of the list.</summary>
sealed class QuietSubjectChecks : IChecks
{
    public string Area => "Quiet subjects";
    public int Minimum => 17;

    public async Task RunAsync(Suite suite)
    {
        var clock = new ShiftedClock();
        await using var w = await World.OpenAsync(suite, "quiet", prefs: p => p.Theme = "Light", clock: clock); var main = w.Main; await w.IndexedAsync();
        List<SubjectItem> Items() => [.. main.SubjectList.Items.Cast<SubjectItem>()]; SubjectItem? Drawer() => Items().FirstOrDefault(s => s.Aside);
        var box = w.Desk.Work.Mailbox; var before = Items();
        suite.Check(Drawer() == null && before.Count > 12, "with recent mail only there is no such row", $"{before.Count}");

        // Time goes on until the eighth-oldest subject has been quiet for half a year.
        var limit = before.Select(s => s.Folder.Latest).Order().ElementAt(7); clock.Advance(limit.AddMonths(6).AddHours(1) - clock.GetLocalNow()); await main.SetOrderAsync(SubjectOrder.LatestActivity); await World.SettleAsync(200);
        var drawer = Drawer(); var old = before.Where(s => s.Folder.Latest <= limit && !s.Folder.HasDraft).ToList();
        suite.Check(drawer is { Open: false } && Items()[^1] == drawer && drawer.Parts == old.Count && old.Count >= 6, "after half a year the quiet ones stand in one closed row, the last of the list", $"{drawer?.Spoken}, {old.Count} expected");
        if (drawer == null) return;
        suite.Check(Items().Count == before.Count - old.Count + 1 && !Items().Any(old.Contains), "and are gone from the rest of it");
        suite.Check(drawer.Spoken.StartsWith($"No mail for 6 months, {old.Count} subjects, closed", StringComparison.Ordinal), "the row says what it holds", drawer.Spoken);

        void Press(SubjectItem item) => World.All<SubjectRowView>((ListBoxItem)main.SubjectList.ItemContainerGenerator.ContainerFromItem(item)).First().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        main.SubjectList.ScrollIntoView(drawer); await World.SettleAsync(200); var place = main.Place; await World.ShotAsync(main, Path.Combine(suite.Evidence, "quiet-closed.png"));
        Press(drawer); await World.SettleAsync(300); int at = Items().IndexOf(drawer); var under = Items().Skip(at + 1).ToList();
        suite.Check(drawer.Open && under.Where(s => !s.Within).SequenceEqual(old.OrderByDescending(s => s.Folder.Latest)) && under.All(s => s.Old) && main.Place == place, "a click opens it with the subjects in the order of the list, and the messages stay as they were", string.Join(" | ", under.Select(s => s.Title)));
        var views = World.All<SubjectRowView>(main.SubjectList).Where(r => r.IsVisible && r.ActualHeight > 0).ToList(); double Name(SubjectRowView r) => World.All<TextBlock>(r).ElementAt(1).In(main.SidePane).Left;
        var seen = views.Where(v => under.Contains(v.DataContext) && v.In(main.SidePane).Bottom <= main.SidePane.ActualHeight + 1).ToList(); var usual = views.FirstOrDefault(v => v.DataContext is SubjectItem { Old: false, Aside: false, Holds: false });
        suite.Check(seen.Count >= 3 && (usual == null || seen.All(v => Name(v) > Name(usual) + 10)), "some of them are in sight at once, set in a little", $"{seen.Count}"); await World.ShotAsync(main, Path.Combine(suite.Evidence, "quiet-open.png"));

        var chosen = under.First(s => !s.Holds); main.SubjectList.SelectedItem = chosen; await World.UntilAsync(() => main.Place.Scope.Id == chosen.Folder.Id && main.Reader.Row?.SubjectId == chosen.Folder.Id, "a quiet subject");
        suite.Check(main.Rows.All(r => r.Row.SubjectId == chosen.Folder.Id), "one of them opens like any subject");
        Press(drawer); await World.SettleAsync(250); suite.Check(!drawer.Open && main.SubjectList.SelectedItem == drawer && main.Place.Scope.Id == chosen.Folder.Id, "closed over it, the row stands for it");
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.SettleAsync(200); await main.NavigateAsync(new Place(ListScope.Subject(chosen.Folder.Id))); await World.SettleAsync(300);
        suite.Check(drawer.Open && main.SubjectList.SelectedItem == chosen, "opened from elsewhere, it is shown in its place"); Press(drawer); await World.SettleAsync(200);

        main.SubjectQuery.Text = chosen.Folder.Name; await World.SettleAsync(250);
        suite.Check(Drawer() == null && Items().Any(s => s.Folder.Id == chosen.Folder.Id && !s.Old), "a search finds it without opening anything first", string.Join(" | ", Items().Select(s => s.Spoken).Take(4)));
        main.SubjectQuery.Text = ""; await World.SettleAsync(250); suite.Check(Drawer() is { Open: false }, "and the row is closed again afterwards");

        // The keyboard
        drawer = Drawer()!; main.SubjectList.FocusRow(drawer); await World.SettleAsync(100);
        await main.SetOrderAsync(SubjectOrder.Alphabetical); await World.SettleAsync(200); suite.Check(Items()[^1].Aside && Items().SkipLast(1).Select(s => s.Folder.Name).SequenceEqual(Items().SkipLast(1).Select(s => s.Folder.Name).Order(StringComparer.CurrentCultureIgnoreCase)), "it is last in every order");
        await main.SetOrderAsync(SubjectOrder.MostMessages); await World.SettleAsync(200); suite.Check(Items()[^1].Aside, "also by activity"); await main.SetOrderAsync(SubjectOrder.LatestActivity);

        // A draft keeps a subject up.
        var message = (await box.ListAsync(ListScope.Subject(chosen.Folder.Id), BoxFilter.All, default)).Rows.First(r => !r.Header.Draft);
        await main.NavigateAsync(new Place(ListScope.Subject(chosen.Folder.Id))); await main.OpenAsync(main.Rows.First(r => r.Key == message.Key)); World.Click(World.ById<Button>(main.Reader, "Reader.Reply")); var reply = await main.ComposerAsync(); await reply.Editor.TypeAsync("Is this still open?");
        await reply.SaveAsync(); await World.UntilAsync(() => Items().Any(s => s.Folder.Id == chosen.Folder.Id && !s.Old), "the subject with a draft to come up", 15);
        suite.Check(Drawer()!.Parts == old.Count - 1, "a subject with a draft is not put away", Drawer()!.Spoken);

        // Nobody has to have it.
        w.Desk.Pref.GatherQuiet = false; w.Desk.Restyle(); await World.SettleAsync(300); suite.Check(Drawer() == null && Items().Count == before.Count && !Items().Any(s => s.Old), "switched off, every subject stands in the list", $"{Items().Count} of {before.Count}");
        w.Desk.Pref.GatherQuiet = true; w.Desk.Restyle(); await World.SettleAsync(300); suite.Check(Drawer() != null, "and switched on it is back");
        clock.Advance(TimeSpan.FromDays(900)); await main.SetOrderAsync(SubjectOrder.LatestActivity); await World.SettleAsync(200); suite.Check(Drawer() == null, "a mailbox in which nothing is recent shows all its subjects");
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors");
    }
}
