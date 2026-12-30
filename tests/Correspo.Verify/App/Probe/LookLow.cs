using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Quick look while developing. How the lines of a draft share a very low window with its text.</summary>
sealed class LookLow : IChecks
{
    public string Area => "Look low";
    public int Minimum => 1;
    public int Order => 902;
    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "low", prefs: p => p.Theme = "Light"); var main = w.Main; int n = 0;
        AddressLines LinesOf(ComposeView v) => (AddressLines)typeof(ComposeView).GetField("lines", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(v)!;
        object? Of(ComposeView v, string name) => typeof(AddressLines).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(LinesOf(v));
        async Task SayAsync(ComposeView v, string when)
        {
            await World.SettleAsync(250); var above = (ScrollViewer)Of(v, "above")!; var head = (StackPanel)Of(v, "head")!; var band = World.ById<Border>(v, "Compose.Tools"); var form = (Grid)Of(v, "form")!;
            var blocks = (System.Collections.IEnumerable)typeof(AddressLines).GetMethod("Blocks", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(LinesOf(v), null)!;
            suite.Metric($"{++n} {when}", $"view {v.ActualHeight:0} band {band.ActualHeight:0} editor {v.Editor.ActualHeight:0} form {form.DesiredSize.Height:0} max {above.MaxHeight:0} viewport {above.ViewportHeight:0} scroll {above.VerticalOffset:0}/{above.ScrollableHeight:0} under {head.Margin.Bottom:0} parted {Of(v, "parted")} beside {Of(v, "beside")} blocks {string.Join(" ", blocks.Cast<ValueTuple<double, double, FrameworkElement>>().Select(b => $"{b.Item1:0}-{b.Item2:0}"))}");
            await World.ShotAsync(main, Path.Combine(suite.Evidence, $"low-{n}.png"));
        }
        void Wheel(ComposeView v, bool down) => ((ScrollViewer)Of(v, "above")!).RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, down ? -120 : 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        main.Width = main.MinWidth; main.Height = main.MinHeight; await World.SettleAsync(300);
        var v = await main.WriteAsync("Low window"); await SayAsync(v, "rest");
        World.Click(World.ById<Button>(v, "Compose.ShowBcc")); await SayAsync(v, "bcc");
        v.Files.Show([new("Route 03 notes.txt", "text/plain", 5, AttachmentKind.File, _ => Task.FromResult(new byte[5]))]); await SayAsync(v, "file");
        Wheel(v, true); await SayAsync(v, "one down"); Wheel(v, false); await SayAsync(v, "one up");
        await w.Desk.DiscardAsync(v.Id); FrameWindow.ForcedTextScale = 1.5; main.Rescale(); await World.SettleAsync(300);
        v = await main.WriteAsync("Low window, large text"); await SayAsync(v, "150%");
        v.SubjectBox.Focus(); v.SubjectBox.BringIntoView(); await SayAsync(v, "150% subject");
        FrameWindow.ForcedTextScale = null; suite.Check(true, "looked");
    }
}
