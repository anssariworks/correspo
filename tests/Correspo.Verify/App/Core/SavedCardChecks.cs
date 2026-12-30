using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>
/// The card that tells of a saved file. "test the living hell out of it. Long names, how it expands and closes, and how how it handles multiple downloads at the same time. Do they stack?
/// Do they go on top of each other? Do they hide the next one?" (the owner, 29 December 2026)
/// </summary>
sealed class SavedCardChecks : IChecks
{
    public string Area => "Saved cards";
    /// <summary>It measures seconds on the clock.</summary>
    public bool Alone => true;
    public int Minimum => 60;
    public int Order => 24;
    sealed record Launch(string Program, string[] Arguments, string Raw);
    const string Long = "Northline_AR26_Chapter_03_Governance_and_Risk_v12_tracked_and_clean_FINAL_for_sign-off.docx";

    public async Task RunAsync(Suite s)
    {
        s.Equal(10_000, SavedCards.Stay, "a card stays ten seconds");
        await using var w = await World.OpenAsync(s, "cards", prefs: p => p.Theme = "Light"); var main = w.Main; var launches = new List<Launch>(); var opened = new List<string>(); string? foldera = @"C:\Stand-in\Foldera.exe";
        FileManager.FolderaPlace = () => foldera; FileManager.ProgramStart = i => { lock (launches) launches.Add(new(i.FileName, [.. i.ArgumentList], i.Arguments)); return true; }; AttachmentStrip.Launched = opened.Add; SavedCards.Pointer = (5, 5);
        try
        {
            await w.DeliverAsync(Mail.Jonas, Mail.Sam, "Papers for Thursday", "<p>Hi Sam,</p><p>Here are the papers for Thursday. The plan of the hall has changed a little: the stage is now on the window side.</p><p>Best,<br>Jonas</p>", [("Papers for Thursday v4.pdf", new byte[1_200_000]), ("Seating plan.xlsx", new byte[84_000]), ("Plan of the hall.docx", new byte[402_000]), ("setup.exe", [77, 90])], name: "Jonas Weber");
            await main.NavigateAsync(new Place(ListScope.Latest)); await World.UntilAsync(() => main.Rows.Any(r => r.Header.Subject == "Papers for Thursday"), "the email", 20); await main.OpenAsync(main.Rows.First(r => r.Header.Subject == "Papers for Thursday")); await World.UntilAsync(() => main.Reader.Files.Items.Count == 4, "its files"); await World.SettleAsync(500);
            await OneAsync(s, w, launches, opened); await PlacesAsync(s, w, launches, v => foldera = v); await NamesAsync(s, w); await SeveralAsync(s, w); await LowAsync(s, w); await TimeAsync(s, w); await MotionAsync(s, w); await ElsewhereAsync(s, w, opened);
        }
        finally { FileManager.FolderaPlace = null; FileManager.ProgramStart = null; AttachmentStrip.Launched = null; AttachmentStrip.SavePath = null; SavedCards.Pointer = null; SavedCards.Stay = 10_000; FrameWindow.ForcedTextScale = null; }
    }

    /// <summary>A folder that is called just this, as a person's folders are.</summary>
    static string Named(Suite s, string name) { string at = System.IO.Path.Combine(s.Folder("cards"), name); System.IO.Directory.CreateDirectory(at); return at; }

    // ---- What every part uses ----------------------------------------------------------------------------------------

    static AttachmentItem Item(string name, int wait = 0) => new(name, "application/octet-stream", 48_000, AttachmentKind.File, async cancel => { if (wait > 0) await Task.Delay(wait, cancel); return [1, 2, 3]; });
    static async Task SaveAsync(World w, string folder, AttachmentItem item)
    {
        AttachmentStrip.SavePath = n => System.IO.Path.Combine(folder, n); Task saving; try { saving = w.Main.Reader.Files.SaveAsync(item); } finally { AttachmentStrip.SavePath = null; } await saving;
    }
    static async Task ClearAsync(World w) { while (w.Main.Saved?.Cards is { Count: > 0 } left) { World.Click(left[^1].Close); await World.SettleAsync(20); } await World.UntilAsync(() => w.Main.Saved == null, "no card"); }
    static Rect On(FrameworkElement e) => new(e.PointToScreen(new()), e.PointToScreen(new(e.ActualWidth, e.ActualHeight)));
    /// <summary>What is wrong with how they stand, or nothing: each whole inside the pane, none touching another, the newest lowest, and everything on each of them inside it.</summary>
    static string Faults(FrameWindow window, int? count = null)
    {
        if (window.Saved is not { } all) return count is null or 0 ? "" : "none is there"; all.UpdateLayout(); window.UpdateLayout(); var faults = new List<string>(); var pane = On(window.Corner); var cards = all.Cards; if (count is { } n && cards.Count != n) faults.Add($"{cards.Count} instead of {n}");
        double size = VisualTreeHelper.GetDpi(window).DpiScaleX * window.TextScale; Rect? above = null;
        foreach (var c in cards)
        {
            var at = On(c.Face); string name = c.File.Title.Length > 24 ? c.File.Title[..24] : c.File.Title; if (at.Left < pane.Left || at.Top < pane.Top || at.Right > pane.Right || at.Bottom > pane.Bottom) faults.Add($"{name} sticks out: {at} in {pane}");
            if (above is { } b && Math.Abs(at.Top - b.Bottom - 8 * size) > 2) faults.Add($"{name} begins {at.Top - b.Bottom:0.#} below the one above it"); above = at;
            foreach (var part in World.All<TextBlock>(c.Face).Where(t => t.IsVisible && t.Text.Length > 0)) { var p = On(part); if (p.Left < at.Left - 1 || p.Right > at.Right + 1 || p.Top < at.Top - 1 || p.Bottom > at.Bottom + 1) faults.Add($"“{part.Text}” lies outside of {name}"); }
        }
        if (above is { } last && (Math.Abs(pane.Right - last.Right - 16 * size) > 2 || Math.Abs(pane.Bottom - last.Bottom - 16 * size) > 2)) faults.Add($"the newest stands {(pane.Right - last.Right) / size:0.#} and {(pane.Bottom - last.Bottom) / size:0.#} from the corner");
        return string.Join("; ", faults.Take(4));
    }
    static TextBlock Name(SavedCards.Card c) => World.ById<TextBlock>(c.Face, "Saved.Name");
    static string Words(SavedCards.Card c) => string.Join(" | ", World.All<TextBlock>(c.Face).Where(t => t.IsVisible && t.FontFamily.Source != Correspo.Shell.Type.Icons.Source).Select(t => t.Text));

    // ---- One file ----------------------------------------------------------------------------------------------------

    static async Task OneAsync(Suite s, World w, List<Launch> launches, List<string> opened)
    {
        var main = w.Main; string folder = Named(s, "Downloads"); var files = main.Reader.Files; string line = main.StatusText;
        Rect text = On(main.Reader.Body), strip = On(files); await SaveAsync(w, folder, files.Items[0]); await World.SettleAsync(300); var card = main.Saved!.Cards.Single();
        s.Equal("Papers for Thursday v4.pdf | Saved in Downloads | Open | Show in folder", Words(card), "a saved file has a card with its name, its folder and the two things to do"); s.Equal("", Faults(main, 1), "it stands in the corner of the reading pane");
        s.Check(On(main.Reader.Body) == text && On(files) == strip && main.StatusText == line, "nothing in the window moves for it, and the bottom line doesn't say it a second time", main.StatusText);
        var icon = World.All<TextBlock>(card.Face).First(); var like = World.All<TextBlock>(files.Chips.First()).First(); s.Check(icon.Text == like.Text && ((SolidColorBrush)icon.Foreground).Color == ((SolidColorBrush)like.Foreground).Color, "it has the icon the file has in the email");
        await World.ShotAsync(main, System.IO.Path.Combine(s.Evidence, "saved-card-light.png")); w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(400);
        s.Equal(((SolidColorBrush)files.Chips.OfType<Button>().First().Background).Color, ((SolidColorBrush)card.Face.Background).Color, "in a dark theme it has exactly the grey of the attachments, also when the theme changes while it stands there"); await World.ShotAsync(main, System.IO.Path.Combine(s.Evidence, "saved-card-dark.png"));
        nint h = new WindowInteropHelper(main.Saved).Handle; s.Check(SendMessageW(h, 0x21, 0, 0) == 3 && (GetWindowLongPtrW(h, -20) & 0x08000000) != 0 && GetWindow(h, 4) == new WindowInteropHelper(main).Handle && !main.Saved.Topmost, "it belongs to its window, never takes the keyboard and doesn't lie over other programs");

        await Hand.ClickAsync(card.Open!); await World.UntilAsync(() => opened.Count == 1, "the file"); s.Equal(System.IO.Path.Combine(folder, "Papers for Thursday v4.pdf"), opened[0], "a real click on Open opens the file from the folder it was saved in"); s.Check(await World.SoonAsync(() => main.Saved == null), "and the card is gone");
        await SaveAsync(w, folder, files.Items[1]); await Hand.ClickAsync(main.Saved!.Cards[0].Show); await World.UntilAsync(() => launches.Count == 1, "the folder"); s.Check(launches[0].Arguments.SequenceEqual(["--folder", folder]) && main.Saved == null && opened.Count == 1, "a real click on Show in folder shows exactly that folder in Foldera, and nothing else happens", string.Join(' ', launches[0].Arguments));
        await SaveAsync(w, folder, files.Items[2]); await Hand.ClickAsync(main.Saved!.Cards[0].Close); s.Check(await World.SoonAsync(() => main.Saved == null) && launches.Count == 1 && opened.Count == 1, "the cross only closes it");
        await SaveAsync(w, folder, files.Items[3]); card = main.Saved!.Cards[0]; s.Check(card.Open == null && Words(card) == "setup.exe | Saved in Downloads | Show in folder" && Math.Abs(card.Show.ActualWidth - (card.Face.ActualWidth - 30)) < 2, "a program is never offered to be opened, and its folder has the whole row", Words(card)); await ClearAsync(w);
        await SaveAsync(w, folder, files.Items[2]); System.IO.File.Delete(System.IO.Path.Combine(folder, "Plan of the hall.docx")); await Hand.ClickAsync(main.Saved!.Cards[0].Open!); s.Check(await World.SoonAsync(() => main.StatusText == "Plan of the hall.docx is no longer there.") && opened.Count == 1, "a file that was moved away meanwhile is said to be gone", main.StatusText);
        await SaveAsync(w, folder, files.Items[0]); await SaveAsync(w, folder, files.Items[0]); s.Equal("", Faults(main, 1), "the same file saved twice has one card"); await ClearAsync(w);
        AttachmentStrip.SavePath = _ => folder; try { await files.SaveAllAsync(); } finally { AttachmentStrip.SavePath = null; } await World.SettleAsync(200); card = main.Saved!.Cards.Single(); s.Check(card.Open == null && Words(card) == "4 attachments | Saved in Downloads | Show in folder" && (Name(card).ToolTip as string)!.Contains("Seating plan", StringComparison.Ordinal), "all saved at once have one card, and pointing at it names them", $"{Words(card)}: {Name(card).ToolTip}");
        await World.ShotAsync(main, System.IO.Path.Combine(s.Evidence, "saved-card-all-dark.png")); await ClearAsync(w); w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(200); launches.Clear(); opened.Clear();
    }

    // ---- Exactly the folder that was picked --------------------------------------------------------------------------

    static async Task PlacesAsync(Suite s, World w, List<Launch> launches, Action<string?> foldera)
    {
        string root = Named(s, "Places"); string[] names = ["Two words", "Arabic العربية", "R&D 100% (final), v2", "It's here; now", "Émile + Zoë", "#1 [draft] {x} ~", "--folder", string.Join('\\', Enumerable.Repeat("A folder deep inside", 12))]; var wrong = new List<string>();
        foreach (var name in names)
            foreach (bool there in new[] { true, false })
            {
                string at = System.IO.Path.Combine(root, name); System.IO.Directory.CreateDirectory(at); foldera(there ? @"C:\Stand-in\Foldera.exe" : null); launches.Clear(); await SaveAsync(w, at, Item($"File, {(there ? 1 : 2)}.pdf"));
                World.Click(w.Main.Saved!.Cards[^1].Show); await World.SoonAsync(() => launches.Count > 0); var l = launches.SingleOrDefault(); string file = System.IO.Path.Combine(at, "File, 2.pdf");
                if (there ? l?.Arguments.SequenceEqual(["--folder", at]) != true : l?.Raw != $"/select,\"{file}\"" || !l.Program.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase)) wrong.Add($"{name}: {l?.Program} {l?.Raw} {string.Join('|', l?.Arguments ?? [])}");
            }
        foldera(@"C:\Stand-in\Foldera.exe"); s.Equal("", string.Join("\n", wrong), $"Show in folder goes to exactly the folder that was picked, in Foldera and without it, for {names.Length} awkward names"); await ClearAsync(w);
    }

    // ---- Names -------------------------------------------------------------------------------------------------------

    static async Task NamesAsync(Suite s, World w)
    {
        var main = w.Main; string folder = Named(s, "A folder with a rather long name for the papers of the annual meeting in spring"); string[] names = ["a.pdf", Long, new string('W', 60) + ".pdf", "A name with very many words in it that goes on and on because somebody wrote a whole sentence, then another one, and in the end the version number 14.pptx", "التقرير السنوي ٢٠٢٦ النسخة النهائية بعد المراجعة والتدقيق اللغوي.docx", "AR26 التقرير السنوي v4 (clean).docx", "no extension at all", "x" + string.Concat(Enumerable.Repeat("_long", 45)) + ".zip"];
        foreach (var name in names)
        {
            await SaveAsync(w, folder, Item(name)); await World.SettleAsync(60); var c = main.Saved!.Cards[^1]; var t = Name(c); var free = new TextBlock { Text = t.Text, FontFamily = t.FontFamily, FontSize = t.FontSize, FontWeight = t.FontWeight, TextWrapping = TextWrapping.Wrap, FlowDirection = t.FlowDirection }; free.Measure(new(t.ActualWidth + .5, double.PositiveInfinity));
            string shown = PlainMarks.Strip(t.Text), disk = System.IO.Path.GetFileName(c.File.Path); bool whole = (shown == name || name.Length > AttachmentStrip.Longest && shown[..60] == name[..60] && shown.EndsWith(disk[^20..], StringComparison.Ordinal)) && System.IO.File.Exists(c.File.Path); // the very longest are shortened on the disk already
            s.Check(whole && !c.Small && t.ActualHeight >= free.DesiredSize.Height - 1 && Faults(main, 1) == "", $"a name of {name.Length} letters can be read whole ({name[..Math.Min(12, name.Length)]})", $"{shown}; {t.ActualHeight:0} of {free.DesiredSize.Height:0} high; {Faults(main, 1)}"); if (name == Long) await World.ShotAsync(main, System.IO.Path.Combine(s.Evidence, "saved-card-long.png")); await ClearAsync(w);
        }
        FrameWindow.ForcedTextScale = 1.5; main.Rescale(); await World.SettleAsync(300); await SaveAsync(w, folder, Item(Long)); await World.SettleAsync(200); var big = main.Saved!.Cards[0]; s.Check(Faults(main, 1) == "" && Math.Abs(On(big.Face).Width - 316 * 1.5 * VisualTreeHelper.GetDpi(main).DpiScaleX) < 3, "at a text size of 150% the card grows along and stays in its corner", $"{Faults(main, 1)}, {On(big.Face).Width}"); await World.ShotAsync(main, System.IO.Path.Combine(s.Evidence, "saved-card-text-150.png")); await ClearAsync(w); FrameWindow.ForcedTextScale = null; main.Rescale(); await World.SettleAsync(300);
    }

    // ---- Several at once ---------------------------------------------------------------------------------------------

    static async Task SeveralAsync(Suite s, World w)
    {
        var main = w.Main; string folder = Named(s, "Papers"); await SaveAsync(w, folder, Item("First.pdf")); await SaveAsync(w, folder, Item(Long)); await SaveAsync(w, folder, Item("Third.xlsx")); await World.SettleAsync(200);
        s.Equal("", Faults(main, 3), "three saved one after the other stand on top of one another, with a gap, and none covers another"); s.Equal("First.pdf, " + Long + ", Third.xlsx", string.Join(", ", main.Saved!.Cards.Select(c => c.File.Title)), "the newest is in the corner"); await World.ShotAsync(main, System.IO.Path.Combine(s.Evidence, "saved-cards-three-light.png"));
        w.Desk.Pref.Theme = "Dark"; w.Desk.Restyle(); await World.SettleAsync(300); await World.ShotAsync(main, System.IO.Path.Combine(s.Evidence, "saved-cards-three-dark.png")); w.Desk.Pref.Theme = "Light"; w.Desk.Restyle(); await World.SettleAsync(300);
        await Hand.ClickAsync(main.Saved!.Cards[1].Close); s.Check(Faults(main, 2) == "" && main.Saved!.Cards.All(c => c.File.Title is "First.pdf" or "Third.xlsx"), "closing the one in the middle leaves the other two, and they close up", Faults(main, 2)); await ClearAsync(w);

        // Fetched side by side, they arrive when they arrive.
        await Task.WhenAll(Enumerable.Range(1, 5).Select(i => SaveAsync(w, folder, Item($"Together {i}.pdf", (6 - i) * 90)))); await World.SettleAsync(150);
        s.Check(Faults(main, 5) == "" && main.Saved!.Cards.Select(c => c.File.Title).SequenceEqual(Enumerable.Range(1, 5).Reverse().Select(i => $"Together {i}.pdf")), "five fetched at the same time each get a card of their own as they arrive", $"{Faults(main, 5)}; {string.Join(", ", main.Saved!.Cards.Select(c => c.File.Title))}");
        s.Check(!main.StatusText.StartsWith("Downloading", StringComparison.Ordinal), "and the bottom line no longer says that something is being fetched", main.StatusText); s.Equal(5, Enumerable.Range(1, 5).Count(i => System.IO.File.Exists(System.IO.Path.Combine(folder, $"Together {i}.pdf"))), "and all five are on the disk"); await ClearAsync(w);

        // The window under them is moved and resized, and the calendar takes its place.
        await SaveAsync(w, folder, Item("First.pdf")); await SaveAsync(w, folder, Item("Second.pdf")); var wrong = new List<string>(); var place = (main.Left, main.Top, main.Width, main.Height);
        foreach (var (x, y, wide, tall) in new[] { (10d, 10d, 1440d, 900d), (60, 40, 1100, 760), (0, 0, 900, 640), (30, 5, 1500, 860) }) { main.Left = x; main.Top = y; main.Width = wide; main.Height = tall; await World.SettleAsync(150); if (Faults(main, 2) is { Length: > 0 } f) wrong.Add($"{wide}x{tall}: {f}"); }
        for (int i = 0; i < 25; i++) { main.Left = 10 + i * 7; main.Top = 10 + i * 3; if (Faults(main, 2) is { Length: > 0 } f) wrong.Add($"moving, step {i}: {f}"); }
        s.Equal("", string.Join("\n", wrong.Take(5)), "they stay in the corner while the window is moved and resized, at every step of it"); (main.Left, main.Top, main.Width, main.Height) = place; await World.SettleAsync(200);
        main.Press(Key.D2, ModifierKeys.Control, MainWindow.PressFrom.List); await World.SettleAsync(900); s.Check(World.All<CalendarView>(main).Any(c => c.IsVisible) && Faults(main, 2) == "", "in the calendar they stand in its corner", $"{Faults(main, 2)}"); main.Press(Key.D1, ModifierKeys.Control, MainWindow.PressFrom.List); await World.SettleAsync(500); s.Equal("", Faults(main, 2), "and back in the mail in that of the email"); await ClearAsync(w);
    }

    static async Task LowAsync(Suite s, World w)
    {
        var main = w.Main; string folder = Named(s, "Low"); double tall = main.Height, wide = main.Width; main.Height = 540; await World.SettleAsync(300);
        for (int i = 1; i <= 5; i++) await SaveAsync(w, folder, Item(i == 2 ? Long : $"Paper {i}.pdf")); await World.SettleAsync(200); var cards = main.Saved!.Cards; s.Check(Faults(main, 5) == "" && cards[0].Small && !cards[^1].Small, "in a low window all five are still in sight: the older ones have one line each", $"{Faults(main, 5)}; {string.Join(",", cards.Select(c => c.Small))}");
        s.Check(cards.All(c => c.Open!.IsVisible && c.Show.IsVisible && c.Close.IsVisible) && (Name(cards[1]).ToolTip as string) == System.IO.Path.Combine(folder, Long), "each with everything that can be done, and the whole name to point at"); await World.ShotAsync(main, System.IO.Path.Combine(s.Evidence, "saved-cards-low.png"));
        for (int i = 6; i <= 20; i++) await SaveAsync(w, folder, Item($"Paper {i}.pdf")); await World.SettleAsync(200); cards = main.Saved!.Cards; s.Check(Faults(main) == "" && cards[^1].File.Title == "Paper 20.pdf" && cards.Count >= 5, "after twenty the newest five are there, and still none covers another", $"{cards.Count}: {Faults(main)}");
        main.Width = main.MinWidth; main.Height = main.MinHeight; await World.SettleAsync(400); s.Check(Faults(main) == "" && main.Saved?.Cards.Count >= 1, "in the smallest window too", $"{main.Saved?.Cards.Count}: {Faults(main)}"); await World.ShotAsync(main, System.IO.Path.Combine(s.Evidence, "saved-cards-smallest.png")); await ClearAsync(w); main.Width = wide; main.Height = tall; await World.SettleAsync(300);
    }

    // ---- How long they stay ------------------------------------------------------------------------------------------

    static async Task TimeAsync(Suite s, World w)
    {
        var main = w.Main; string folder = Named(s, "Time"); int Count() => main.Saved?.Cards.Count ?? 0; async Task<double> GoneAsync(int left) { var watch = Stopwatch.StartNew(); while (Count() > left && watch.Elapsed.TotalSeconds < 30) await Task.Delay(20); return watch.Elapsed.TotalSeconds; }
        await SaveAsync(w, folder, Item("Ten seconds.pdf")); double took = await GoneAsync(0); s.Check(took is > 9.3 and < 12, "left alone, a card goes by itself after ten seconds", $"{took:0.0} s");
        SavedCards.Stay = 2500; await SaveAsync(w, folder, Item("One.pdf")); await Task.Delay(1000); await SaveAsync(w, folder, Item("Two.pdf")); double first = await GoneAsync(1); string left = string.Join(",", main.Saved!.Cards.Select(c => c.File.Title)); double second = await GoneAsync(0); s.Check(left == "Two.pdf" && first is > 1 and < 2.4 && second is > .5 and < 2, "each has its own time: the older one goes first and the newer one stays for the rest of its own", $"{first:0.0} s, then {left} for {second:0.0} s");
        // The pointer lies where the card appears. It was there before, and says nothing.
        await SaveAsync(w, folder, Item("Under the pointer.pdf")); Hand.Point(main.Saved!.Cards[0].Face); s.Check(!main.Saved.Held, "a pointer that only happens to lie there doesn't hold it"); took = await GoneAsync(0); s.Check(took < 4, "so it goes as usual", $"{took:0.0} s");
        await SaveAsync(w, folder, Item("Held 1.pdf")); await SaveAsync(w, folder, Item("Held 2.pdf")); SavedCards.Pointer = (900, 700); for (int i = 0; i < 45 && main.Saved != null; i++) { Hand.Point(main.Saved.Cards[^1].Face, aside: i % 2 == 0 ? 6 : -6); await Task.Delay(100); } s.Check(Count() == 2 && main.Saved!.Held, "while somebody points at one, none of them goes", $"{Count()}");
        Hand.Point(main.Saved!.Cards[1].Face, away: true); s.Check(!main.Saved.Held, "once the pointer has left, they are let go"); took = await GoneAsync(0); s.Check(took is > 2.5 and < 5, "and go after three seconds more", $"{took:0.0} s"); SavedCards.Pointer = (5, 5); SavedCards.Stay = 10_000;
    }

    // ---- How they come and go ----------------------------------------------------------------------------------------

    static async Task MotionAsync(Suite s, World w)
    {
        var main = w.Main; string folder = Named(s, "Motion"); if (!SystemParameters.ClientAreaAnimation) { s.Check(true, "Windows has animations switched off on this PC, so there is nothing to see"); return; }
        w.Desk.Pref.Animations = true; await SaveAsync(w, folder, Item("Below.pdf")); await World.SettleAsync(400);
        async Task<List<(double Ms, double Top, string Over)>> WatchAsync(SavedCards.Card watched, double ms)
        {
            var seen = new List<(double, double, string)>(); var watch = Stopwatch.StartNew(); void Look(object? o, EventArgs e)
            {
                if (main.Saved is not { } all || !all.Cards.Contains(watched)) return; var cards = all.Cards.Where(c => c.Place.IsVisible).ToList(); string over = "";
                for (int i = 1; i < cards.Count; i++) if (On(cards[i].Face).Top < On(cards[i - 1].Face).Bottom - 1) over = $"{cards[i].File.Title} over {cards[i - 1].File.Title}"; seen.Add((watch.Elapsed.TotalMilliseconds, On(watched.Face).Top, over));
            }
            CompositionTarget.Rendering += Look; await Task.Delay((int)ms); CompositionTarget.Rendering -= Look; return seen;
        }
        var older = main.Saved!.Cards[0]; double start = On(older.Face).Top; var saving = SaveAsync(w, folder, Item("New.pdf")); var seen = await WatchAsync(older, 600); await saving; double end = On(older.Face).Top; var steps = seen.Select(x => x.Top).ToList(); double largest = steps.Zip(steps.Skip(1), (a, b) => Math.Abs(b - a)).DefaultIfEmpty(0).Max();
        s.Check(end < start - 50 && steps.Distinct().Count() >= 5 && steps.Zip(steps.Skip(1), (a, b) => b - a).All(d => d <= 1), "a new card pushes the older one up in one smooth movement", $"{start:0} to {end:0} in {steps.Distinct().Count()} steps of at most {largest:0}, {seen.Count} pictures"); s.Equal("", seen.Select(x => x.Over).FirstOrDefault(o => o.Length > 0) ?? "", "and at no moment do they lie over each other"); s.Equal("", Faults(main, 2), "afterwards both stand in their places");
        var newest = main.Saved!.Cards[1]; World.Click(newest.Close); seen = await WatchAsync(older, 600); steps = [.. seen.Select(x => x.Top)]; s.Check(Math.Abs(On(older.Face).Top - start) <= 1 && steps.Distinct().Count() >= 5 && steps.Zip(steps.Skip(1), (a, b) => b - a).All(d => d >= -1), "and when it closes, the older one sinks back into the corner as smoothly", $"back at {On(older.Face).Top:0} of {start:0} in {steps.Distinct().Count()} steps");
        // Quick hands: closing one while the next is still arriving, and saving while the last is on its way out.
        for (int i = 0; i < 6; i++) { await SaveAsync(w, folder, Item($"Quick {i}.pdf")); await Task.Delay(40); World.Click(main.Saved!.Cards[0].Close); await Task.Delay(30); } await World.SettleAsync(500); s.Check(Faults(main, 1) == "" && main.Saved!.Cards[0].File.Title == "Quick 5.pdf" && main.Saved.Cards[0].Face.Opacity > .99, "saving and closing in quick turns leaves exactly the last one, whole", Faults(main, 1));
        World.Click(main.Saved!.Cards[0].Close); await Task.Delay(60); await SaveAsync(w, folder, Item("At the last moment.pdf")); await World.SettleAsync(500); s.Equal("", Faults(main, 1), "one saved while the last is still going has its place"); World.Click(main.Saved!.Cards[0].Close); s.Check(await World.SoonAsync(() => main.Saved == null), "and with the last one their window is gone, so nothing stays behind"); w.Desk.Pref.Animations = false;
    }

    // ---- While writing, by keyboard, and in other windows ------------------------------------------------------------

    static async Task ElsewhereAsync(Suite s, World w, List<string> opened)
    {
        var main = w.Main; string folder = Named(s, "Elsewhere"); opened.Clear(); main.Activate(); var v = await main.WriteAsync("While writing"); await v.Editor.FocusAsync(true); await World.SettleAsync(300); await SaveAsync(w, folder, Item("Beside a draft.pdf")); await World.SettleAsync(200); s.Check(v.Editor.HasKeyboard && Faults(main, 1) == "", "a card that comes while somebody writes leaves the keyboard in the text", Faults(main, 1));
        await Hand.ClickAsync(main.Saved!.Cards[0].Open!); s.Check(v.Editor.HasKeyboard && opened.Count == 1, "and so does a click on it", $"{v.Editor.HasKeyboard}, {opened.Count}"); await w.Desk.DiscardAsync(v.Id); await World.SettleAsync(300);

        main.Activate(); await SaveAsync(w, folder, Item("By keyboard.pdf")); await SaveAsync(w, folder, Item("By keyboard 2.pdf")); main.List.Focus(); await World.SettleAsync(100); await Hand.PressAsync(Key.F6); await Hand.PressAsync(Key.F6); var cards = main.Saved!.Cards; s.Check(await World.SoonAsync(() => cards[1].Open!.IsKeyboardFocused), "F6 goes from the email to the newest card", $"{Keyboard.FocusedElement}"); s.Check(main.Saved.Held, "which then waits");
        await Hand.PressAsync(Key.Tab); s.Check(cards[1].Show.IsKeyboardFocused, "Tab goes on to its folder", $"{Keyboard.FocusedElement}"); await Hand.PressAsync(Key.Escape); s.Check(await World.SoonAsync(() => main.Saved?.Cards.Count == 1 && main.IsActive), "Escape closes that one and goes back to the window", $"{main.Saved?.Cards.Count}, {main.IsActive}"); await ClearAsync(w);

        var row = main.Rows.First(r => r.Header.Subject == "Papers for Thursday"); var other = new PreviewWindow(w.Desk, "Another window", new Grid()) { Width = 700, Height = 500 }; other.Show(); await World.SettleAsync(200); string path = System.IO.Path.Combine(folder, "Made there.pdf"); System.IO.File.WriteAllText(path, "x"); FileManager.Saved(w.Desk, other, [path]); await World.SettleAsync(200);
        s.Check(Faults(other, 1) == "" && main.Saved == null, "what is saved in another window has its card there", Faults(other, 1)); other.Close(); await World.SettleAsync(300); s.Check(main.Saved?.Cards is [{ File.Title: "Made there.pdf" }] && Faults(main, 1) == "", "and it comes to the main one when that window closes at once", $"{main.Saved?.Cards.Count}, {Faults(main, 1)}");
        await Hand.ClickAsync(main.Saved!.Cards[0].Open!); s.Check(await World.SoonAsync(() => opened.Contains(path)), "where it still opens"); s.Check(await World.SoonAsync(() => main.Saved == null), "and then goes");
        AttachmentStrip.SavePath = _ => folder; try { await Commands.SaveAsync(main, [.. main.Rows.Take(3).Select(r => r.Row)]); } finally { AttachmentStrip.SavePath = null; } await World.SettleAsync(200); s.Check(main.Saved?.Cards is [{ Open: null }] && Words(main.Saved!.Cards[0]) == "3 messages | Saved in Elsewhere | Show in folder", "three emails saved together have one card too", main.Saved == null ? "none" : Words(main.Saved.Cards[0])); await ClearAsync(w);
    }

    [DllImport("user32.dll")] static extern nint SendMessageW(nint window, uint message, nint w, nint l);
    [DllImport("user32.dll")] static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll")] static extern nint GetWindow(nint window, uint which);
}
