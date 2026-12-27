using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Nothing casts a shadow, what deletes turns red, and a mail folder can be made where one is needed.</summary>
sealed class MenuChecks : IChecks
{
    public string Area => "Menus and folders";
    public int Minimum => 14;
    public int Order => 27;

    static IEnumerable<Visual> Under(DependencyObject root)
    {
        if (root is Visual v) yield return v;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var deep in Under(VisualTreeHelper.GetChild(root, i))) yield return deep;
    }
    /// <summary>Everything from the root of the popup's own window down.</summary>
    static string Shadows(DependencyObject inside)
    {
        var top = inside; while (VisualTreeHelper.GetParent(top) is { } up) top = up;
        return string.Join(", ", Under(top).OfType<UIElement>().Where(e => e.Effect != null).Select(e => $"{e.GetType().Name} {(e as FrameworkElement)?.Name}"));
    }
    static void Point(UIElement at, bool on) => at.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = on ? UIElement.MouseEnterEvent : UIElement.MouseLeaveEvent });

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "menus", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync();
        var item0 = main.Row(h => !h.Outgoing, "a received email"); await main.OpenAsync(item0); var row = item0.Row; await World.SettleAsync(200);

        // ---- No shadows ----
        var menu = UI.Pop(main.List, Commands.Menu(main, [row]), PlacementMode.Center);
        // The theme slides a menu down while it opens, step by step in a window that is sent whole each time. Here it stands where it belongs from its first moment.
        static double Moved(FrameworkElement? frame) => frame == null ? double.NaN : frame.RenderTransform.Value.OffsetY; FrameworkElement? Frame(Control of, string name) => of.Template?.FindName(name, of) as FrameworkElement;
        suite.Equal(0d, Moved(Frame(menu, "Border")), "a menu is there at once and doesn't slide"); await World.SettleAsync(350);
        suite.Equal("", Shadows(menu), "a menu casts no shadow");
        var follow = menu.Items.OfType<MenuItem>().First(i => (string)i.Header == "Follow up"); follow.IsSubmenuOpen = true; suite.Equal(0d, Moved(Frame(follow, "SubmenuBorder")), "nor does the one beside it"); await World.SettleAsync(350);
        var inner = follow.Items.OfType<MenuItem>().First(); suite.Check(inner.IsVisible && Shadows(inner) == "", "and neither does the menu that opens from one of its rows", Shadows(inner));
        await World.ShotAsync(main, Path.Combine(suite.Evidence, "menu-submenu-light.png"));
        follow.IsSubmenuOpen = false; await World.SettleAsync(100);

        // ---- Red for what deletes ----
        var gone = menu.Items.OfType<MenuItem>().First(i => (string)i.Header == "Delete"); Color Look(string key) => ((SolidColorBrush)gone.FindResource(key)).Color;
        suite.Equal(Palette.Of("CloseRed"), Look("SubtleFillColorSecondaryBrush"), "Delete in the menu lies on red under the pointer"); menu.IsOpen = false; await World.SettleAsync(100);
        var delete = main.CommandButton(MailCommand.Delete); Color Word() => ((SolidColorBrush)World.All<TextBlock>(delete).First(t => t.Text == "Delete").Foreground).Color; var rest = Word();
        Point(delete, true); await World.SettleAsync(60); suite.Check(Word() == Colors.White && ((SolidColorBrush)delete.FindResource("HoverVeil")).Color == Palette.Of("CloseRed") && ((SolidColorBrush)delete.FindResource("PickVeil")).Color == Palette.Of("CloseRedDown"), "Delete in the command bar turns red under the pointer and darker when pressed");
        Point(delete, false); await World.SettleAsync(60); suite.Check(Word() == rest, "and looks like its neighbours at rest");
        suite.Check(!main.CommandButton(MailCommand.Archive).Resources.Contains("HoverVeil"), "Archive doesn't, because nothing is lost by it");
        foreach (var item in main.FolderMenu(w.Desk.Work.Mailbox.Folders.First(f => f.Kind == FolderKind.Deleted)).OfType<MenuItem>().Where(i => ((string)i.Header).StartsWith("Empty", StringComparison.Ordinal))) suite.Check(item.Resources.Contains("HoverVeil"), "emptying a folder is red as well");

        // ---- Lists that open from fields ----
        var host = new Window { Width = 320, Height = 200, ShowActivated = false, ShowInTaskbar = false }; var box = new ComboBox { ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0, Margin = new(20) }; host.Content = box; host.Show(); await World.SettleAsync(150);
        box.IsDropDownOpen = true; suite.Equal(0d, Moved(Frame(box, "DropDownBorder")), "a list under a field is there at once as well"); await World.SettleAsync(250); var first = (ComboBoxItem?)box.ItemContainerGenerator.ContainerFromIndex(0); suite.Check(first != null && Shadows(first) == "", "a list under a field casts none", first == null ? "no list" : Shadows(first)); host.Close();

        // ---- The new-folder button ----
        var add = World.ById<Button>(main, "Folders.Add"); var line = World.ById<Button>(main, "Go.Folders");
        suite.Check(add.IsVisible && add.IsEnabled && Math.Abs(add.TranslatePoint(new(0, add.ActualHeight / 2), main).Y - line.TranslatePoint(new(0, line.ActualHeight / 2), main).Y) < 1 && add.TranslatePoint(new(add.ActualWidth, 0), main).X <= line.TranslatePoint(new(line.ActualWidth, 0), main).X, "a plus stands at the end of the Mail folders row");
        w.Desk.Pref.FoldersOpen = false; main.Shades.Use(main.ListPane);
        NewFolder.Answer = near => (near.Length == 0 ? "Harbour project" : "wrong", false);
        try { World.Click(add); await World.UntilAsync(() => w.Desk.Work.Mailbox.Folders.Any(f => f.Name == "Harbour project"), "the folder"); await World.SettleAsync(300); }
        finally { NewFolder.Answer = null; }
        var made = w.Desk.Work.Mailbox.Folders.Single(f => f.Name == "Harbour project");
        suite.Check((await w.Desk.Work.Provider.FoldersAsync(made.Account, default)).Any(f => f.Name == "Harbour project"), "it is really in the mailbox, not only on this PC");
        suite.Check(w.Desk.Pref.FoldersOpen && World.All<Button>(main).Any(b => b.IsVisible && Equals(b.Tag, made.Account + "|" + made.Id)), "and the folders open to show it");
        NewFolder.Answer = near => ("Tides", near == "Harbour project");
        try { World.Click(main.FolderMenu(made).OfType<MenuItem>().First(i => (string)i.Header == "New folder…")); await World.UntilAsync(() => w.Desk.Work.Mailbox.Folders.Any(f => f.Name == "Tides"), "the inner folder"); }
        finally { NewFolder.Answer = null; }
        suite.Equal(made.Id, w.Desk.Work.Mailbox.Folders.Single(f => f.Name == "Tides").ParentId, "from the menu of a folder a new one can go inside it");

        // ---- The window that asks ----
        async Task<T> During<T>(Func<Task> open, string title, Func<Dialog, Task<T>> look)
        {
            var result = new TaskCompletionSource<T>(); var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) }; int tries = 0;
            timer.Tick += async (_, _) => { if (Application.Current.Windows.OfType<Dialog>().LastOrDefault(d => d.IsLoaded && d.Title.StartsWith(title, StringComparison.Ordinal)) is not { } d) { if (++tries > 50) { timer.Stop(); result.TrySetException(new TimeoutException(title)); } return; } timer.Stop(); try { result.TrySetResult(await look(d)); } catch (Exception ex) { result.TrySetException(ex); } finally { if (d.IsVisible) d.Close(); } };
            timer.Start(); await open(); return await result.Task;
        }
        string places = await During(() => NewFolder.AskAsync(main, made.Account, made), "New folder", async d =>
        {
            await World.SettleAsync(250); await World.ShotAsync(d, Path.Combine(suite.Evidence, "new-folder-light.png")); var where = World.ById<ComboBox>(d, "NewFolder.Where");
            World.ById<TextBox>(d, "Dialog.Input").Text = "Tides"; World.Click(World.ById<Button>(d, "Dialog.Create")); await World.SettleAsync(80);
            string said = string.Join("|", World.All<TextBlock>(d).Where(t => t.Text.Contains("already", StringComparison.Ordinal)).Select(t => t.Text)); return $"{((ComboBoxItem)where.SelectedItem).Content}".Trim() + " / " + said;
        });
        suite.Equal("In Harbour project / There is already a folder with this name here.", places, "it offers the folder it was asked from, and a name that is taken is refused before anything is sent");
        string picked = await During(() => { _ = Task.CompletedTask; FolderPicker.Ask(main, "Move to folder", made.Account); return Task.CompletedTask; }, "Move to folder", async d =>
        {
            await World.SettleAsync(250); await World.ShotAsync(d, Path.Combine(suite.Evidence, "move-to-folder-light.png")); var list = World.All<ListBox>(d).First();
            NewFolder.Answer = _ => ("Quay walls", false); try { World.Click(World.ById<Button>(d, "Folders.New")); await World.UntilAsync(() => list.SelectedItem is ListBoxItem { Tag: MailFolder { Name: "Quay walls" } }, "the new folder in the list"); } finally { NewFolder.Answer = null; }
            return ((MailFolder)((ListBoxItem)list.SelectedItem).Tag).Name;
        });
        suite.Equal("Quay walls", picked, "Move to folder can make a folder on the way and chooses it");
    }
}
