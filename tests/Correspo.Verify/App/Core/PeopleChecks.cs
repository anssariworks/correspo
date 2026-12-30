using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>People who become recipients by themselves: typed addresses, names that are edited where they stand, and somebody mentioned in the text.</summary>
sealed class PeopleChecks : IChecks
{
    public string Area => "People as you write";
    public int Minimum => 14;
    public int Order => 27;

    static string Who(RecipientBox b) => string.Join(" ", b.People.Select(p => p.Address));
    static void Type(RecipientBox b, string text) { b.Input.Focus(); b.Input.Text = text; b.Input.CaretIndex = text.Length; }

    public async Task RunAsync(Suite s)
    {
        await using var w = await World.OpenAsync(s, "people", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync();
        var v = await main.WriteAsync("People"); v.To.Set([], ""); await World.SettleAsync(150);
        Type(v.To, "first@north.example"); s.Check(v.To.People.Count == 0, "an address stays text while it may still go on");
        s.Check(await World.SoonAsync(() => Who(v.To) == "first@north.example") && v.To.Input.Text == "" && v.To.Input.IsKeyboardFocused, "a moment later it is a recipient, without Enter, and the caret goes on after it", $"{Who(v.To)} | {v.To.Input.Text}");
        Type(v.To, "."); await World.SettleAsync(100); s.Check(v.To.People.Count == 0 && v.To.Input.Text == "first@north.example.", "a dot straight after it means that the address goes on", $"{Who(v.To)} | {v.To.Input.Text}");
        Type(v.To, "first@north.example "); await World.SettleAsync(60); s.Equal("first@north.example", Who(v.To), "a space settles it at once");
        Type(v.To, "second@north.co"); await World.SettleAsync(1600); s.Check(v.To.People.Count == 1 && v.To.Input.Text == "second@north.co", "an ending that may become a longer one waits", Who(v.To));
        Type(v.To, "second@north.com"); s.Check(await World.SoonAsync(() => v.To.People.Count == 2), "and settles once it is whole", Who(v.To));
        Type(v.To, "third"); await World.SettleAsync(1300); s.Check(v.To.People.Count == 2 && v.To.Input.Text == "third", "a word that is no address stays what it is", Who(v.To)); v.To.Set(v.To.People.ToList(), "");
        Type(v.To, "third@north.example "); await World.SettleAsync(100); s.Equal("first@north.example second@north.com third@north.example", Who(v.To), "three of them stand in their order");

        // Edited where it stands.
        Button Chip(int at) => World.All<NamePanel>(v.To).First().Children.OfType<Button>().ElementAt(at);
        Chip(0).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent }); await World.SettleAsync(150);
        var panel = World.All<NamePanel>(v.To).First(); s.Check(panel.Children.IndexOf(v.To.Input) == 0 && v.To.Input.Text.Contains("first@north.example"), "a double-click turns a name into text in its own place, not at the end", $"{panel.Children.IndexOf(v.To.Input)}: {v.To.Input.Text}");
        Type(v.To, "1st@north.example "); await World.SettleAsync(150); s.Equal("1st@north.example second@north.com third@north.example", Who(v.To), "and what it becomes stays there");
        // One with a name ends with a bracket. That alone settles nothing while somebody changes it, and a space does.
        v.To.Set([new("Tom Ellery", "tom@north.example"), new("", "last@north.example")], ""); await World.SettleAsync(100); Chip(0).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent }); await World.SettleAsync(150);
        v.To.Input.Text = v.To.Input.Text.Replace("Tom", "Thomas"); await World.SettleAsync(150); s.Check(v.To.People.Count == 1 && v.To.Input.Text == "Thomas Ellery <tom@north.example>", "a name with its address that is being changed stays text", $"{Who(v.To)} | {v.To.Input.Text}");
        v.To.Input.Text += " "; await World.SettleAsync(150); s.Check(v.To.People.Count == 2 && v.To.People[0].Name == "Thomas Ellery" && v.To.Input.Text == "", "until a space at its end makes it a name again, in its own place", $"{Who(v.To)} | {v.To.Input.Text}"); v.To.Set([], "");
        // A comma in the name, and a pause while an address is being changed, end nothing either.
        async Task Open(MailAddress p) { v.To.Set([p, new("", "last@north.example")], ""); await World.SettleAsync(100); Chip(0).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent }); await World.SettleAsync(150); }
        await Open(new("Ellery, Tom", "tom@north.example")); s.Check(v.To.People.Count == 1 && v.To.Input.Text == "Ellery, Tom <tom@north.example>", "a name with a comma in it opens and stays open", $"{Who(v.To)} | {v.To.Input.Text}");
        v.To.Input.Text += ","; await World.SettleAsync(150); s.Check(v.To.People.Count == 2 && v.To.People[0] is { Name: "Ellery, Tom", Address: "tom@north.example" } && v.To.Input.Text == "", "until a comma after it makes it a name again", $"{Who(v.To)} | {v.To.Input.Text}");
        await Open(new("", "tom@north.example")); v.To.Input.Text = "tom@north.exampl"; v.To.Input.CaretIndex = v.To.Input.Text.Length; await Task.Delay(1300); s.Check(v.To.People.Count == 1 && v.To.Input.Text == "tom@north.exampl", "an address that is being changed waits as long as somebody thinks", $"{Who(v.To)} | {v.To.Input.Text}"); v.To.Set([], "");

        // Named in the text.
        var core = v.Editor.CoreWebView2!; await core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", """{"enabled":true}""");
        async Task Write(string text) { foreach (char c in text) { string k = System.Text.Json.JsonSerializer.Serialize(c.ToString()); await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", c == '\n' ? """{"type":"keyDown","key":"Enter","windowsVirtualKeyCode":13,"text":"\r"}""" : $$"""{"type":"keyDown","key":{{k}},"text":{{k}}}"""); } }
        await core.ExecuteScriptAsync("editor.focus()"); await Write("Hello @Dana"); await Task.Delay(900); await World.SettleAsync(200); await World.ShotAsync(main, Path.Combine(s.Evidence, "mention.png")); await Write("\n"); 
        s.Check(await World.SoonAsync(() => v.To.People.Any(p => p.Same(Mail.Dana))), "somebody mentioned with @ is added to To", Who(v.To)); int count = v.To.People.Count;
        string text = System.Text.RegularExpressions.Regex.Replace(await v.Editor.HtmlAsync(), "<[^>]*>", "").Replace("&nbsp;", " ").Replace('\u00a0', ' '); s.Check(text.Contains("Hello @Dana"), "their name stands in the text", text.Trim());
        // The list may still show the answer to the letters before, and a quick Enter must not take somebody who doesn't fit any more.
        await Write("and @"); await Task.Delay(700); await World.SettleAsync(100);
        async Task<string> Listed() => await core.ExecuteScriptAsync("document.getElementById('people').hidden ? '' : [...document.getElementById('people').children].map(r => r.textContent).join('|')");
        s.Check((await Listed()).Contains('|'), "an @ alone offers several people", await Listed()); int rest = v.To.People.Count;
        await Write("zzz\n"); await World.SettleAsync(500); s.Equal(rest, v.To.People.Count, "a name that fits nobody, and Enter at once, adds nobody"); await World.ShotAsync(main, Path.Combine(s.Evidence, "mention-nobody.png"));
        await Write("and @Dana"); await Task.Delay(900); await Write("\n"); await World.SettleAsync(500); s.Equal(count, v.To.People.Count, "mentioned twice, they are a recipient once");
        s.Equal(0, World.Unhandled.Count, "no unhandled errors with people");
    }
}
