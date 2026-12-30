using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>What every place with an editor has in common: the menu of the right mouse button, the small help while writing, and people named with an @.</summary>
static class WritingTools
{
    /// <param name="help">Whether words are put right here. A signature is a name and an address, and stays as it is typed.</param>
    /// <param name="attach">Puts the copied picture beside the text as a file, where there is a place for files.</param>
    public static void Equip(MailEditorView editor, Desk desk, FrameWindow window, bool help = true, Func<Task>? attach = null)
    {
        if (help) editor.Help = () => new(desk.Pref.Capitals, desk.Pref.FixMistakes, desk.Pref.MarkGrammar, Foreign);
        editor.WordRefused += _ => desk.Say(NotLearnt, problem: true);
        editor.DrawMenu = menu => Pop(editor, Items(editor, menu, desk, window, attach), new Rect(menu.At, new Size(0, 0)));
    }

    const string NotLearnt = "Windows could not add this word to its dictionary.";
    /// <summary>A keyboard for another language in Latin letters is set up on this PC. A word that is a slip in English may be right in that one.</summary>
    static bool Foreign => InputLanguageManager.Current.AvailableInputLanguages?.OfType<System.Globalization.CultureInfo>().Any(c => c.TwoLetterISOLanguageName != "en" && c.NativeName.Length > 0 && c.NativeName[0] < 'ɐ') == true;

#if CHECKS
    /// <summary>Stands in for the clipboard, which belongs to whoever uses the PC.</summary>
    internal static byte[]? Copied;
#endif
    internal static bool PictureCopied
    {
        get
        {
#if CHECKS
            if (Copied != null) return true;
#endif
            try { return Clipboard.ContainsData("PNG") || Clipboard.ContainsImage(); } catch (System.Runtime.InteropServices.ExternalException) { return false; } // another program is holding the clipboard
        }
    }
    /// <summary>The copied picture as a PNG file, or null. Most programs hand one over as it is, with what is see-through in it.</summary>
    internal static async Task<byte[]?> PictureAsync()
    {
#if CHECKS
        if (Copied != null) return Copied;
#endif
        try
        {
            if (Clipboard.GetData("PNG") is MemoryStream { Length: > 8 } ready) return ready.ToArray();
            if (Clipboard.GetImage() is not { } picture) return null;
            picture = picture is { CanFreeze: true } ? (System.Windows.Media.Imaging.BitmapSource)picture.GetAsFrozen() : picture;
            return await Task.Run(() => { var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(picture) } }; using var into = new MemoryStream(); png.Save(into); return into.ToArray(); });
        }
        catch (System.Runtime.InteropServices.ExternalException) { return null; }
    }

    static IEnumerable<Control> Items(MailEditorView editor, EditorMenu menu, Desk desk, FrameWindow window, Func<Task>? attach)
    {
        void Do(Func<Task> work) => _ = desk.Guard(async () => { if (!editor.Ready) return; await work(); await editor.FocusAsync(false); }, "Could not change the text.");
        void Run(EditorCommand command, string? value = null) => Do(() => editor.ExecAsync(command, value));
        MenuItem Command(string name, EditorCommand command, string keys = "", bool enabled = true, string? value = null) => Option(name, () => Run(command, value), keys, enabled: enabled).Id("Text." + command + (value == null ? "" : "." + value));
        MenuItem Under(string name, IEnumerable<Control> items) { var m = new MenuItem { Header = name }.Signed(); foreach (var i in items) m.Items.Add(i); return m; }

        // What is wrong here comes first, because that is why most people click on it.
        List<Control> right = [];
        if (menu.Slip.Length > 0)
        {
            var put = Option(menu.Put, () => Do(() => editor.SettleSlipAsync(true)), icon: Symbol(Icons.Tick)).Id("Text.Slip"); put.FontWeight = FontWeights.SemiBold; right.Add(put);
            right.Add(Option("Leave it as it is", () => Do(() => editor.SettleSlipAsync(false)), icon: Symbol(Icons.Close)).Id("Text.SlipLeave"));
        }
        foreach (string word in menu.Spelling.Take(5)) { var item = Option(word, () => Do(() => editor.SwapWordAsync(word))).Id("Text.Spelling"); item.Icon = null; item.FontWeight = FontWeights.SemiBold; right.Add(item); }
        if (menu.Misspelt)
        {
            if (menu.Spelling.Count == 0) right.Add(Option("No suggestions", () => { }, enabled: false).Id("Text.NoSpelling"));
            right.Add(Option("Add to dictionary", () => Do(async () => { if (!await editor.LearnWordAsync(menu.Word)) desk.Say(NotLearnt, problem: true); }), icon: Symbol(Icons.Add)).Id("Text.Learn"));
        }
        foreach (var item in right) yield return item;
        if (right.Count > 0) yield return new Separator();

        yield return Command("Cut", EditorCommand.Cut, "Ctrl+X", menu.Selected); yield return Command("Copy", EditorCommand.Copy, "Ctrl+C", menu.Selected);
        yield return Command("Paste", EditorCommand.Paste, "Ctrl+V"); yield return Command("Paste text only", EditorCommand.PasteText, "Ctrl+Shift+V");
        if (attach != null && PictureCopied) yield return Option("Paste as attachment", () => _ = attach()).Id("Text.PasteFile");
        if (menu.Word.Length > 1 && menu.Word.All(c => char.IsLetter(c) || c is '-' or '\'' or '’'))
        {
            yield return new Separator();
            yield return Under("Synonyms", Others(menu.Word, menu.Before, word => Do(() => editor.SwapWordAsync(word)), () => Links.Browse(window, Synonyms.Page(menu.Word)))).Id("Text.Synonyms");
        }
        if (menu.Number > 0 || menu.Bullets) { yield return new Separator(); foreach (var item in TextMenus.Beginnings(menu.Number, menu.ListAbove, Run, window)) yield return item; }
        if (menu.Picture)
        {
            yield return new Separator(); yield return Command("Crop", EditorCommand.CropPicture);
            yield return Under("Place", [Command("In line with the text", EditorCommand.PlacePicture, value: "inline"), Command("On the left", EditorCommand.PlacePicture, value: "left"), Command("On the right", EditorCommand.PlacePicture, value: "right"), Command("Centred", EditorCommand.PlacePicture, value: "center")]);
            yield return Under("Size", [Command("Original", EditorCommand.SizePicture, value: "original"), Command("75%", EditorCommand.SizePicture, value: "75"), Command("50%", EditorCommand.SizePicture, value: "50"), Command("25%", EditorCommand.SizePicture, value: "25")]);
        }
        else if (menu.InTable) { yield return new Separator(); foreach (var item in TextMenus.Table(editor.State, Run, window)) yield return item; }
        yield return new Separator(); yield return Command("Select all", EditorCommand.SelectAll, "Ctrl+A");
    }
    static IEnumerable<Control> Others(string word, string before, Action<string> take, Action more)
    {
        var groups = Synonyms.For(word, before);
        foreach (var group in groups)
        {
            foreach (string other in group) { var item = Option(other, () => take(other)).Id("Text.Synonym"); item.Icon = null; yield return item; }
            yield return new Separator();
        }
        yield return Option("More synonyms…", more, icon: Symbol(Icons.Globe)).Id("Text.MoreSynonyms");
    }

    /// <summary>An @ in the text names somebody from these lines, or anybody who can be found for them. Whoever is named is added to the first line, unless they are in one already.</summary>
    public static void Mentions(MailEditorView editor, params RecipientBox[] lines)
    {
        editor.People = async text =>
        {
            bool Fits(MailAddress p) => text.Length == 0 || p.Address.StartsWith(text, StringComparison.OrdinalIgnoreCase) || p.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase) || p.Name.Contains(" " + text, StringComparison.CurrentCultureIgnoreCase);
            var here = lines.SelectMany(l => l.People).Where(Fits).ToList();
            var others = await lines[0].KnownAsync(text);
            return [.. here.Concat(others).Where(p => p.Address.Length > 0).DistinctBy(p => p.Address.ToLowerInvariant()).Take(5).Select(p => new Mentioned(p.Name, p.Address))];
        };
        editor.PersonMentioned += p => { if (!lines.Any(l => l.People.Any(x => x.Same(p.Address)))) lines[0].Add([new MailAddress(p.Name, p.Address)]); };
    }
}
