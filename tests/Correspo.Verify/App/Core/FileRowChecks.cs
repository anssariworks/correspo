using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>“Save all” in every width a reader can have: it is always beside a file, never on top of one, and never alone in a row.</summary>
sealed class FileRowChecks : IChecks
{
    public string Area => "Save all";
    public int Minimum => 12;
    public int Order => 23;
    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "rows", prefs: p => p.Theme = "Dark"); int tried = 0, words = 0, icons = 0; var alone = new List<string>(); var over = new List<string>(); var gone = new List<string>(); var tall = new List<string>(); var cut = new List<string>();
        string[][] sets = [["Plan.pdf", "Budget.xlsx"], ["Quarterly review of the second floor, final version 3.docx", "Budget.xlsx"], ["Quarterly review of the second floor, final version 3.docx", "Minutes of the meeting of 14 December with all comments.pdf"],
            ["Plan.pdf", "Budget.xlsx", "Photo of the entrance.jpg"], [.. Enumerable.Range(1, 5).Select(i => $"Drawing {i}.dwg")], [.. Enumerable.Range(1, 11).Select(i => $"Attachment number {i} of the tender.pdf")], ["مراجعة النسخة العربية النهائية.docx", "الجدول.xlsx", "Plan.pdf"]];
        foreach (var names in sets)
        {
            var strip = new AttachmentStrip(w.Desk, w.Main); strip.Show([.. names.Select(n => new AttachmentItem(n, "application/octet-stream", 48_000, AttachmentKind.File, _ => Task.FromResult(Array.Empty<byte>())))]);
            for (int width = 250; width <= 1300; width += 13)
            {
                strip.Measure(new(width, double.PositiveInfinity)); strip.Arrange(new(0, 0, width, strip.DesiredSize.Height)); strip.UpdateLayout(); tried++; string at = $"{names.Length} files, {width} wide";
                Rect Of(FrameworkElement e) => e.TransformToAncestor(strip).TransformBounds(new(e.RenderSize)); var chips = strip.Chips.Select(Of).ToList(); var shown = World.All<Button>(strip).Where(b => AutomationProperties.GetAutomationId(b) == "Attachments.SaveAll" && b.Visibility == Visibility.Visible).ToList();
                if (shown.Count != 1) { gone.Add(at); continue; } var all = Of(shown[0]); if (shown[0].ActualWidth > 60) words++; else icons++;
                if (!chips.Any(c => c.Top < all.Bottom - 4 && c.Bottom > all.Top + 4)) alone.Add(at); if (chips.Any(c => { var x = Rect.Intersect(c, all); return !x.IsEmpty && x.Width > 1 && x.Height > 1 && c.Bottom <= strip.ActualHeight + 1; })) over.Add(at);
                if (all.Right > width + all.Width / 2 || all.Left < 0) gone.Add(at); double end = chips.Max(c => c.Bottom); if (end > strip.ActualHeight + 1) cut.Add($"{at}: {strip.ActualHeight:0} for files that end at {end:0}"); if (strip.ActualHeight > end + 1) tall.Add($"{at}: {strip.ActualHeight:0} for files that end at {end:0}");
            }
        }
        suite.Equal("", string.Join("; ", alone.Take(5)), $"it stands beside a file in all {tried} layouts"); suite.Equal("", string.Join("; ", over.Take(5)), "never on top of one"); suite.Equal("", string.Join("; ", gone.Take(5)), "and is always there, once"); suite.Equal("", string.Join("; ", tall.Take(5)), "no empty row is left below the files"); suite.Equal("", string.Join("; ", cut.Take(5)), "and none of them is cut off or has to be scrolled to");
        suite.Check(words > 100 && icons > 20, "in words where there is room, else as an icon", $"{words} and {icons}");
        await EverywhereAsync(suite, w);
    }

    /// <summary>"All attachments HAVE to be fully visible. and I don't care how much from the screen it takes."</summary>
    static async Task EverywhereAsync(Suite suite, World w)
    {
        var main = w.Main; const int many = 17; main.Width = 1320; main.Height = 860;
        var files = Enumerable.Range(1, many).Select(i => ($"{(i % 3 == 0 ? "Quarterly review of the second floor, version " : "Drawing ")}{i}.pdf", new byte[1000 * i])).ToArray();
        await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Many files", "<p>Hi Sam,</p><p>All drawings of the second floor. Please look at every one of them.</p>", files, name: "Jonas Weber");
        await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Many files"), "the email", 20); await main.OpenAsync(main.Rows.First(r => r.Header.Subject == "Many files")); await World.UntilAsync(() => main.Reader.Files.Items.Count == many, "its files"); await World.SettleAsync(600);
        // What is in sight is inside every part around it that cuts off, up to the window.
        static string Hidden(AttachmentStrip strip, Window window)
        {
            var root = (FrameworkElement)window.Content; var missing = new List<string>();
            foreach (var chip in strip.Chips)
            {
                var at = chip.TransformToAncestor(root).TransformBounds(new(chip.RenderSize));
                for (DependencyObject? e = System.Windows.Media.VisualTreeHelper.GetParent(chip); e is FrameworkElement around && e != root; e = System.Windows.Media.VisualTreeHelper.GetParent(e)) if (around is ScrollContentPresenter or AttachmentStrip or DockPanel && at.Bottom > around.TransformToAncestor(root).TransformBounds(new(around.RenderSize)).Bottom + 1) { missing.Add($"{AutomationProperties.GetName(chip)} ends at {at.Bottom:0}, {around.GetType().Name} at {around.TransformToAncestor(root).TransformBounds(new(around.RenderSize)).Bottom:0}"); break; }
            }
            return string.Join("; ", missing.Take(4)) + (strip.Chips.Count() == many ? "" : $" {strip.Chips.Count()} of {many}");
        }
        suite.Equal("", Hidden(main.Reader.Files, main), $"all {many} files of an email are in sight while reading"); suite.Check(main.Reader.Body.ActualHeight >= 90, "and the text still has room", $"{main.Reader.Body.ActualHeight:0}"); await World.ShotAsync(main, System.IO.Path.Combine(suite.Evidence, "files-many-reading.png"));
        main.Height = 620; await World.SettleAsync(500); suite.Equal("", Hidden(main.Reader.Files, main), "in a low window too, where more stand side by side"); suite.Check(main.Reader.Files.Density == 2 && main.Reader.Body.ActualHeight >= 60, "with room for the text", $"{main.Reader.Files.Density}, {main.Reader.Body.ActualHeight:0}");
        var cut = main.Reader.Files.Chips.Select(c => (Name: AutomationProperties.GetName(c), Shown: World.All<TextBlock>(c).First(t => t.IsVisible && t.Text.Contains(".pdf", StringComparison.Ordinal)).Text, Tip: c.ToolTip as string)).Where(c => c.Shown.Contains('…')).ToList();
        suite.Check(cut.Count > 0 && cut.All(c => c.Name.StartsWith("Quarterly", StringComparison.Ordinal) && c.Shown.StartsWith("Q", StringComparison.Ordinal) && c.Shown.EndsWith(c.Name[^6..], StringComparison.Ordinal) && c.Tip!.StartsWith(c.Name, StringComparison.Ordinal)), "only long names are cut, in the middle, and pointing at one shows it whole", string.Join(", ", cut.Take(3).Select(c => c.Shown))); await World.ShotAsync(main, System.IO.Path.Combine(suite.Evidence, "files-many-low.png"));
        main.Height = 860; await World.SettleAsync(500); suite.Check(main.Reader.Files.Density < 2 && Hidden(main.Reader.Files, main) == "" && main.Reader.Files.Chips.All(c => World.All<TextBlock>(c).All(t => !t.Text.Contains('…'))), "and back in a taller one every name is whole again", $"{main.Reader.Files.Density}, {Hidden(main.Reader.Files, main)}");

        var row = main.Rows.First(r => r.Header.Subject == "Many files"); var old = main.Compose; await w.Desk.ComposeAsync(main, ComposeMode.Forward, row.Row, Mail.Sam); var v = await main.ComposedAsync(old); await World.UntilAsync(() => v.Files.Items.Count == many, "the files of the forward", 20); await World.SettleAsync(600);
        suite.Equal("", Hidden(v.Files, main), "all of them are in sight in a forward"); suite.Check(v.Editor.ActualHeight >= 50 && v.To.IsVisible && v.SubjectBox.IsVisible, "with the recipients, the subject and the text", $"{v.Editor.ActualHeight:0}"); await World.ShotAsync(main, System.IO.Path.Combine(suite.Evidence, "files-many-forward.png"));
        await main.CloseDraftAsync(main.Drafts[0]); await World.SettleAsync(300);
    }
}
