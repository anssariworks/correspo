using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>“Save all” in every width a reader can have: it is always beside a file, never on top of one, and never alone in a row.</summary>
sealed class FileRowChecks : IChecks
{
    public string Area => "Save all";
    public int Minimum => 5;
    public int Order => 23;
    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "rows", prefs: p => p.Theme = "Dark"); int tried = 0, words = 0, icons = 0; var alone = new List<string>(); var over = new List<string>(); var gone = new List<string>(); var tall = new List<string>();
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
                if (all.Right > width + all.Width / 2 || all.Left < 0) gone.Add(at); double end = Math.Min(chips.Max(c => c.Bottom), 4 * 46 + 3 * 8); if (strip.ActualHeight > end + 1) tall.Add($"{at}: {strip.ActualHeight:0} for files that end at {end:0}");
            }
        }
        suite.Equal("", string.Join("; ", alone.Take(5)), $"it stands beside a file in all {tried} layouts"); suite.Equal("", string.Join("; ", over.Take(5)), "never on top of one"); suite.Equal("", string.Join("; ", gone.Take(5)), "and is always there, once"); suite.Equal("", string.Join("; ", tall.Take(5)), "no empty row is left below the files");
        suite.Check(words > 100 && icons > 20, "in words where there is room, else as an icon", $"{words} and {icons}");
    }
}
