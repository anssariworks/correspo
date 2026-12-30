using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Correspo.Shell;

/// <summary>What each version brought. The same short points stand in the email after an update and on the page where versions are published.</summary>
static class News
{
    internal sealed record Part(string Title, List<string> Points);
    internal sealed record Release(Version Version, List<Part> Parts);
    /// <summary>The first version that was published. Whoever comes from there has seen no news yet.</summary>
    static readonly Version first = new(1, 0, 0);
    public static Version Current { get; } = Assembly.GetExecutingAssembly().GetName().Version is { } v ? new(v.Major, v.Minor, v.Build) : first;

    /// <summary>Every version after the one whose news was seen, up to this one, the newest first.</summary>
    /// <param name="told">Null when nobody has written it down yet.</param>
    public static List<Release> Since(string? told, Version? now = null)
    {
        var from = Version.TryParse(told, out var v) ? v : first; return [.. All().Where(r => r.Version > from && r.Version <= (now ?? Current))];
    }
    /// <summary>The news of this version alone, for somebody who asks for it again. A version that only mends something shows what the one before it brought.</summary>
    public static List<Release> Latest(Version? now = null) => [.. All().Where(r => r.Version <= (now ?? Current)).Take(1)];
    internal static List<Release> All()
    {
        List<Release> all = []; using var list = Assembly.GetExecutingAssembly().GetManifestResourceStream("News.txt"); if (list == null) return all;
        using var text = new StreamReader(list);
        while (text.ReadLine() is { } line)
            if (line.StartsWith("## ")) all[^1].Parts.Add(new(line[3..], [])); else if (line.StartsWith("# ")) all.Add(new(Version.Parse(line[2..]), [])); else if (line.StartsWith("- ")) all[^1].Parts[^1].Points.Add(line[2..]);
        return all;
    }
}

/// <summary>
/// An email from Correspo itself after an update. It has the look of one and is none: it is drawn here, stands in no mailbox, search or count, and is gone once it has been looked at.
/// </summary>
sealed class NewsView : DockPanel
{
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = true, FocusVisualStyle = null };
    public NewsView(IReadOnlyList<News.Release> news, DateTimeOffset now, Action delete)
    {
        double side = Metric.ReaderSide; string title = "New in Correspo " + news[0].Version;
        var subject = Wrapped(title, "Ink", Type.Subject); subject.FontWeight = FontWeights.SemiBold; subject.VerticalAlignment = VerticalAlignment.Center; subject.Id("News.Subject"); AutomationProperties.SetHeadingLevel(subject, AutomationHeadingLevel.Level1);
        var bin = IconButton("Delete", Icons.Delete, delete).Id("News.Delete"); bin.VerticalAlignment = VerticalAlignment.Top;
        var top = new DockPanel { Margin = new(side, Space.X3, side - Space.X2, 0) }; top.DockIn(bin, Dock.Right); top.DockIn(subject); this.DockIn(top, Dock.Top);

        // The sender's circle holds Correspo's own mark, where a person has initials.
        double size = Metric.Command + Space.X1; var face = PeopleWindow.Face(size, Type.Body, out _); face.Margin = new(0, 0, Space.X3, 0);
        var mark = new Image { Source = BitmapDecoder.Create(new Uri("pack://application:,,,/Correspo;component/correspo.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Where(f => f.PixelWidth >= 48).MinBy(f => f.PixelWidth), Width = 22, Height = 22 }; System.Windows.Media.RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality); face.Child = mark;
        var from = LabelText("Correspo", "Ink", Type.Body, true); var when = LabelText("", "Sub", Type.Caption); when.Timed(() => when.Text = CalendarTime.Clock(now.LocalDateTime), true); when.VerticalAlignment = VerticalAlignment.Center;
        var name = new DockPanel(); name.DockIn(when, Dock.Right); name.DockIn(from); var to = LabelText("To  You", "Sub", Type.Secondary); to.Margin = new(0, Space.X1, 0, 0);
        var who = new StackPanel(); who.Children.Add(name); who.Children.Add(to); var line = new DockPanel { Margin = new(side, Space.X3, side, Space.X4) }; line.DockIn(face, Dock.Left); line.DockIn(who); this.DockIn(line, Dock.Top); this.DockIn(Rule(), Dock.Top);

        var page = new StackPanel { Margin = new(side, Space.X5, side, Space.X6), MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
        TextBlock Text(string text, string ink = "Ink", double size = Type.Body) { var t = Wrapped(text, ink, size); t.LineHeight = size * 1.55; return t; }
        page.Children.Add(Text("Correspo has been updated. This is what's new."));
        foreach (var release in news)
        {
            if (news.Count > 1) { var version = LabelText("Version " + release.Version, "Ink", Type.Title, true); version.Margin = new(0, Space.X6, 0, 0); AutomationProperties.SetHeadingLevel(version, AutomationHeadingLevel.Level2); page.Children.Add(version); }
            foreach (var part in release.Parts)
            {
                var head = LabelText(part.Title, "Ink", Type.Body, true); head.Margin = new(0, Space.X5, 0, Space.X2); AutomationProperties.SetHeadingLevel(head, AutomationHeadingLevel.Level3); page.Children.Add(head);
                foreach (string point in part.Points)
                {
                    var row = new DockPanel { Margin = new(0, 0, 0, Space.X1) }; var dot = Text("•", "Sub"); dot.Width = Space.X5; row.DockIn(dot, Dock.Left); row.DockIn(Text(point)); page.Children.Add(row);
                }
            }
        }
        var end = Text("This email deletes itself when you leave it. To read it again, open Preferences and go to About.", "Sub", Type.Secondary); end.Margin = new(0, Space.X6, 0, 0); end.Id("News.End"); page.Children.Add(end);
        scroll.Content = page; scroll.Named(title).Id("News.Body"); this.DockIn(scroll); this.Id("News");
        PreviewKeyDown += (_, e) => { if (e.Key is Key.Delete or Key.Escape && Keyboard.Modifiers == 0) { e.Handled = true; delete(); } };
    }
    public void Read() => scroll.Focus();
    internal ScrollViewer Body => scroll;
}

public sealed partial class MainWindow
{
    NewsView? news; Button? newsTab;
    internal NewsView? NewsShown => news;
    /// <summary>After an update, the news of every version since the last one that was used. A new user has nothing to compare with, and somebody who opened an email or a link gets that instead and the news the next time.</summary>
    void TellNews(bool first)
    {
        string now = News.Current.ToString(); if (Pref.Told == now) return;
        if (!first && News.Since(Pref.Told) is { Count: > 0 } fresh) ShowNews(fresh);
        Pref.Told = now; Desk.SavePreferences();
    }
    internal void ShowNews(IReadOnlyList<News.Release> what)
    {
        if (what.Count == 0) return; ShowCalendar(false); opening.Stop(); turning++; Uncover();
        if (active != null) { _ = active.View?.SaveAsync(); active = null; }
        LeaveMessage(null); foreach (var d in drafts) d.View?.Show(false);
        news = new(what, Desk.Clock.GetUtcNow(), CloseNews); stage.Children.Add(news);
        newsTab = TabButton("New in Correspo", Icons.Mail, () => ShowCalendar(false)).Id("Tab.News"); var close = TabClose("Close this tab", CloseNews); close.Click += (_, e) => e.Handled = true; ((StackPanel)newsTab.Content).Children.Add(close);
        newsTab.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; CloseNews(); } }; tabs.Children.Add(newsTab);
        reader.Visibility = Visibility.Collapsed; summaryPane.Visibility = Visibility.Collapsed; HideWaiting(); Mark(); newsTab.BringIntoView(); ShowCommands(); Summarise(); news.Read();
    }
    internal void CloseNews()
    {
        if (news == null) return;
        DropNews(); ReturnToReader(); ShowCommands(); if (list.SelectedItems.Count == 1) list.FocusRow(list.SelectedItem!);
    }
    /// <summary>It was looked at and something else takes its place, so it is gone.</summary>
    void DropNews() { if (news == null) return; stage.Children.Remove(news); tabs.Children.Remove(newsTab); news = null; newsTab = null; }
}
