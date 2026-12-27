using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Correspo.Shell;
using Correspo.Surface;
using MimeKit;

namespace Correspo.Verify;

/// <summary>Signatures from the editor to the recipient's mailbox. It is an area of its own, so it runs beside the Preferences.</summary>
sealed class SignatureChecks : IChecks
{
    public string Area => "Signatures";
    public int Minimum => 41;
    public int Order => 61;

    const string Marker = "Northline Studio, third floor";

    public async Task RunAsync(Suite suite)
    {
        var folder = suite.Folder("import"); var logo = PreferencesDriver.Png(120, 40, Color.FromRgb(13, 116, 151)); string picture = Path.Combine(folder, "logo.png"); await File.WriteAllBytesAsync(picture, logo);
        string profile, id;
        var w = await World.OpenAsync(suite, "signatures", prefs: p => p.Theme = "Light");
        await using (w)
        {
            profile = w.Profile; var store = w.Desk.Work.Drafts;
            await w.Desk.ComposeAsync(w.Main, ComposeMode.New, null, Post.Sam); var c = await w.Main.ComposedAsync();
            Preferences.Open(c.Window(), "Signatures"); var p = Preferences.Current(w.Desk)!; var s = p.Signatures!; await s.Ready; await World.SettleAsync();
            suite.Equal("Signatures", p.Page, "Edit signatures lands on the Signatures page");
            suite.Check(World.ById<TextBlock>(p, "Signatures.Empty").IsVisible && !World.ById<TextBox>(p, "Signatures.Name").IsVisible, "an empty page says how to begin");
            await World.ShotAsync(p, Path.Combine(suite.Evidence, "signatures-empty.png"));

            // Create one, name it, write in it and add a picture.
            World.Click(World.ById<Button>(p, "Signatures.Create")); await World.UntilAsync(() => s.Current != null && s.Editor.Ready, "the new signature", 20);
            id = s.Current!.Id; s.NameBox.Text = "Studio"; await s.Editor.WriteAsync(Marker);
            World.Click(World.ById<Button>(p, "Signature.Bold")); await World.SettleAsync(80);
            SignaturePage.Picked = () => picture;
            try { World.Click(World.ById<Button>(p, "Signature.Picture")); await World.UntilAsync(() => s.Current!.Images.Count == 1, "the picture to be saved"); } finally { SignaturePage.Picked = null; }
            await World.UntilAsync(() => !s.Dirty, "the autosave");
            var kept = (await store.SignaturesAsync(default)).Single();
            suite.Check(kept.Name == "Studio" && kept.Html.Contains(Marker, StringComparison.Ordinal), "name and text save by themselves", kept.Html);
            suite.Equal(Post.Hash(logo), Post.Hash(await store.ReadAsync(kept.Images.Single(), default)), "with the picture's own bytes");
            suite.Check(kept.Images.Single() is { Inline: true, ContentId: { Length: > 0 } cid } && kept.Html.Contains("cid:" + cid, StringComparison.Ordinal), "stored inline under a content id");
            PreferencesDriver.Choose(p, "Signatures.New", "Studio"); PreferencesDriver.Choose(p, "Signatures.Reply", "Studio");
            await World.ShotAsync(p, Path.Combine(suite.Evidence, "signatures-light.png"));

            // Names.
            await s.DuplicateAsync(); await World.UntilAsync(() => s.Current?.Name == "Studio copy" && s.Editor.Ready, "the copy");
            suite.Check((await store.SignaturesAsync(default)).Count == 2 && s.Current!.Images.Count == 1, "Duplicate copies text and picture");
            s.NameBox.Text = "studio"; await World.SettleAsync(500);
            suite.Check(p.MessageText.Contains("already", StringComparison.Ordinal) && (await store.SignaturesAsync(default)).Count(x => x.Name.Equals("studio", StringComparison.OrdinalIgnoreCase)) == 1, "a name in use is refused", p.MessageText);
            s.NameBox.Text = ""; await World.SettleAsync(80); suite.Check(p.MessageText.Length > 0, "and so is an empty one", p.MessageText);
            s.NameBox.Text = "Short"; await World.UntilAsync(() => s.Current!.Name == "Short" && !s.Dirty, "the rename");
            await s.Editor.CoreWebView2!.ExecuteScriptAsync("document.execCommand('selectAll'); document.execCommand('insertText', false, 'Regards, S.')"); await World.UntilAsync(() => s.Current!.Html.Contains("Regards, S.", StringComparison.Ordinal), "the short text");
            suite.Equal(0, s.Current!.Images.Count, "a picture deleted from the text leaves the signature");

            // The formatting buttons.
            string Stored() => s.Current!.Html;
            await s.Editor.EvalAsync("document.execCommand('selectAll')"); await World.SettleAsync(60); World.Click(World.ById<Button>(p, "Signature.Italic"));
            bool Slanted() => Stored().Contains("<i", StringComparison.Ordinal) || Stored().Contains("<em", StringComparison.Ordinal) || Stored().Contains("italic", StringComparison.Ordinal);
            await World.UntilAsync(Slanted, "italic text in the store"); suite.Check((await store.SignaturesAsync(default)).Single(x => x.Name == "Short").Html == Stored(), "Italic formats the selected text and is saved", Stored());
            await s.Editor.EvalAsync("getSelection().collapseToEnd()"); World.Click(World.ById<Button>(p, "Signature.Table"));
            MenuItem? Two() => PresentationSource.CurrentSources.OfType<PresentationSource>().Where(x => x.RootVisual != null).SelectMany(x => World.All<MenuItem>(x.RootVisual)).FirstOrDefault(m => m.Header as string == "2 rows, 2 columns");
            await World.UntilAsync(() => Two() != null, "the table menu"); var two = Two()!; two.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); if (ItemsControl.ItemsControlFromItemContainer(two) is ContextMenu menu) menu.IsOpen = false;
            await World.UntilAsync(() => Stored().Contains("<td", StringComparison.Ordinal), "the table in the store"); suite.Equal("2 4", $"{Stored().Count("<tr")} {Stored().Count("<td")}", "the table menu inserts the table it names");

            // Switching right after typing.
            await s.Editor.CoreWebView2!.ExecuteScriptAsync("document.execCommand('insertText', false, ' Typed last.')"); await World.UntilAsync(() => s.Dirty, "the change to be noticed");
            s.List.Items.OfType<ListBoxItem>().First(i => (string)i.Tag == id).IsSelected = true; await s.Ready; await World.UntilAsync(() => s.Current?.Id == id, "the other signature");
            suite.Check((await store.SignaturesAsync(default)).First(x => x.Name == "Short").Html.Contains("Typed last.", StringComparison.Ordinal), "switching saves what was typed a moment before");
            suite.Check((await s.Editor.HtmlAsync()).Contains(Marker, StringComparison.Ordinal) && !(await s.Editor.HtmlAsync()).Contains("Typed last", StringComparison.Ordinal), "and shows only the other signature");
            suite.Equal(null, w.Desk.Pref.SignedBy("practice", Post.Sam).New, "the default waits for Save changes");

            // Closing right after typing.
            await s.Editor.CoreWebView2!.ExecuteScriptAsync("getSelection().selectAllChildren(document.querySelector('[contenteditable]')); getSelection().collapseToEnd(); document.execCommand('insertText', false, ' Open daily')"); await World.UntilAsync(() => s.Dirty, "the change to be noticed");
            await p.CloseAsync("Save");
            suite.Check((await store.SignaturesAsync(default)).First(x => x.Id == id).Html.Contains("Open daily", StringComparison.Ordinal), "closing saves what was typed a moment before");
            p = await w.OpenPreferencesAsync("Signatures"); s = p.Signatures!; await World.UntilAsync(() => s.Editor.Ready && s.Current?.Id == id, "the editor", 20);
            await s.Editor.WriteAsync(" Second visit"); await World.UntilAsync(() => s.Dirty, "the change to be noticed"); _ = s.FlushAsync(); p.Close(); await World.UntilAsync(() => Preferences.Current(w.Desk) == null, "the window to close");
            suite.Check((await store.SignaturesAsync(default)).First(x => x.Id == id).Html.Contains("Second visit", StringComparison.Ordinal), "closing in the middle of a save doesn't lose it");
            suite.Equal(new SignatureDefaults(id, id), w.Desk.Pref.SignedBy("practice", Post.Sam), "Save changes sets both defaults");
        }

        w = await World.OpenAsync(suite, "signatures", profile, p => p.Theme = "Dark");
        await using (w)
        {
            var main = w.Main; var store = w.Desk.Work.Drafts; await w.IndexedAsync();
            var kept = (await store.SignaturesAsync(default)).First(x => x.Id == id);
            suite.Check(w.Desk.Pref.SignedBy("practice", Post.Sam).New == id && kept.Html.Contains(Marker, StringComparison.Ordinal) && Post.Hash(await store.ReadAsync(kept.Images.Single(), default)) == Post.Hash(logo), "signature, picture and defaults survive a restart");

            // New mail: once, and it arrives with its picture.
            var old = main.Compose; await w.Desk.ComposeAsync(main, ComposeMode.New, null, Post.Sam); var c = await main.ComposedAsync(old);
            string html = await c.Editor.HtmlAsync(); suite.Equal("1 1", $"{html.Count("data-signature")} {html.Count(Marker)}", "a new message holds the signature once");
            await World.UntilAsync(() => c.Draft != null, "the draft"); await World.SettleAsync(300);
            suite.Equal("120", await c.Editor.EvalAsync("document.querySelector('[data-signature] img')?.naturalWidth"), "and shows its picture");
            var shorter = (await store.SignaturesAsync(default)).First(x => x.Name == "Short");
            await c.SignAsync(shorter); html = await c.Editor.HtmlAsync();
            suite.Equal("1 0 1", $"{html.Count("data-signature")} {html.Count(Marker)} {html.Count("Regards, S.")}", "switching replaces the signature");
            await c.SignAsync(kept); html = await c.Editor.HtmlAsync();
            suite.Equal("1 1 0", $"{html.Count("data-signature")} {html.Count(Marker)} {html.Count("Regards, S.")}", "and switching back replaces it again");
            c.To.Input.Text = Post.Dana; c.To.Take(false); await c.To.ResolveAsync(); c.SubjectBox.Text = "Signature check";
            World.Click(c.SendButton); await World.UntilAsync(() => w.Delivered(Post.Dana, "Signature check").Count == 1, "delivery", 20);
            var mime = w.Delivered(Post.Dana, "Signature check").Single(); var parts = mime.BodyParts.OfType<MimePart>().Where(x => x.ContentType.MediaType == "image").ToList();
            suite.Equal(1, (mime.HtmlBody ?? "").Count(Marker), "the recipient holds the signature once");
            suite.Check(parts.Count == 1 && Post.Hash(Post.Content(parts[0])) == Post.Hash(logo) && (mime.HtmlBody ?? "").Contains("cid:" + parts[0].ContentId, StringComparison.Ordinal), "and one copy of its picture, shown in the text", $"{parts.Count} pictures");

            // Reply: once, above the history.
            await main.ShownAsync(Post.Route, h => h.From.Address == Post.Dana && !h.Outgoing);
            old = main.Compose; await w.Desk.ComposeAsync(main, ComposeMode.Reply, main.Reader.Row); c = await main.ComposedAsync(old); html = await c.Editor.HtmlAsync();
            suite.Equal("1 1", $"{html.Count("data-signature")} {html.Count(Marker)}", "a reply holds the signature once");
            suite.Check(html.IndexOf(Marker, StringComparison.Ordinal) < html.IndexOf("Dana Whitfield", StringComparison.Ordinal), "above the quoted message");

            // Import, with everything a hostile or broken file can bring.
            var p = await w.OpenPreferencesAsync("Signatures"); var s = p.Signatures!; await World.UntilAsync(() => s.Editor.Ready && s.Current != null, "the editor", 20);
            Directory.CreateDirectory(Path.Combine(folder, "Work_files")); await File.WriteAllBytesAsync(Path.Combine(folder, "Work_files", "image 001.png"), logo); await File.WriteAllBytesAsync(Path.Combine(folder, "Work_files", "fake.png"), Encoding.ASCII.GetBytes("<script>alert(1)</script>"));
            await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(folder)!, "outside.png"), "x"); await File.WriteAllBytesAsync(Path.Combine(Path.GetDirectoryName(folder)!, "outside.png"), logo);
            string file = Path.Combine(folder, "Work.htm");
            await File.WriteAllTextAsync(file, """
                <html><head><meta http-equiv=Content-Type content="text/html; charset=utf-8"><style>p.Mso{color:#C00000;font-family:Georgia}</style><script>document.title='x'</script></head>
                <body onload="alert(1)"><div class="correspo-signature" data-signature="stolen"><p class=Mso onclick="alert(2)">Sam Haddad, <a href="javascript:alert(3)">Northline</a> <a href="https://northline.example/">site</a></p>
                <!--[if gte vml 1]><v:imagedata src="Work_files/image%20001.png"/><![endif]--><img width=60 src="Work_files/image%20001.png" onerror="alert(4)"><img src="Work_files/fake.png"><img src="../outside.png"><img src="https://northline.example/banner.png">
                <a title="x class=z" href="https://northline.example/2">two</a><iframe src="https://northline.example/f"></iframe></div></body></html>
                """, new UTF8Encoding(false));
            async Task<Signature> Import(string path) { SignaturePage.Picked = () => path; try { await s.ImportAsync(); return s.Current!; } finally { SignaturePage.Picked = null; } }
            var work = await Import(file); string low = work.Html.ToLowerInvariant();
            suite.Equal("Work", work.Name, "an imported signature takes the file's name");
            suite.Check(!new[] { "script", "alert", "onload", "onclick", "onerror", "iframe" }.Any(low.Contains), "scripts and active content are removed from it", work.Html);
            suite.Check(low.Contains("#c00000") && low.Contains("georgia") && low.Contains("https://northline.example/\""), "its look and links stay", work.Html);
            suite.Check(!low.Contains("data-signature") && !low.Contains("correspo-") && low.Contains("title=\"x class=z\""), "marks that would confuse drafts are removed, and nothing else", work.Html);
            suite.Check(work.Images.Count == 1 && Post.Hash(await store.ReadAsync(work.Images[0], default)) == Post.Hash(logo) && low.Contains("cid:" + work.Images[0].ContentId!.ToLowerInvariant()), "its picture comes along, and files outside its folder or of another kind don't", $"{work.Images.Count} pictures, {work.Html}");
            suite.Check(p.MessageText.Contains("2 pictures were missing", StringComparison.Ordinal) && p.MessageText.Contains("stays on the internet", StringComparison.Ordinal), "the page says what was left out", p.MessageText);
            await World.SettleAsync(300); suite.Equal("120", await s.Editor.EvalAsync("document.querySelector('img[src*=cid]')?.naturalWidth"), "the imported picture is shown in the editor");
            await World.ShotAsync(p, Path.Combine(suite.Evidence, "signatures-imported-dark.png"));
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); string arabic = Path.Combine(folder, "عربي.htm");
            await File.WriteAllBytesAsync(arabic, Encoding.GetEncoding(1256).GetBytes("<html><head><meta charset=windows-1256></head><body dir=rtl><p>سام حداد، مصمم أول</p></body></html>"));
            suite.Check((await Import(arabic)) is { Name: "عربي" } a && a.Html.Contains("سام حداد، مصمم أول", StringComparison.Ordinal) && a.Html.Contains("rtl", StringComparison.Ordinal), "an Arabic file in Windows' older encoding stays readable", s.Current!.Html);
            var blank = Path.Combine(folder, "Blank.htm"); await File.WriteAllTextAsync(blank, "<html><body><script>1</script></body></html>"); int count = s.All.Count; await Import(blank);
            suite.Check(s.All.Count == count && p.MessageText.Contains("no text or pictures", StringComparison.Ordinal), "an empty file is refused with a reason", p.MessageText);
            await s.Editor.PastedAsync("<html><body><!--StartFragment--><p data-signature=\"x\" class=\"correspo-signature\">Pasted line<script>alert(5)</script></p><!--EndFragment--></body></html>", "Pasted line");
            await World.UntilAsync(() => s.Current!.Html.Contains("Pasted line", StringComparison.Ordinal), "the paste to save"); suite.Check(!s.Current!.Html.Contains("alert", StringComparison.Ordinal) && !s.Current.Html.Contains("data-signature", StringComparison.Ordinal), "pasted text is cleaned too", s.Current.Html);

            // Deleting asks first, and clears the default even when the window is cancelled.
            foreach (var i in s.List.Items.OfType<ListBoxItem>()) if ((string)i.Tag == id) i.IsSelected = true;
            await s.Ready; Dialog.Asked.Clear(); int answer = -1; Dialog.Answer = (_, _) => answer;
            try
            {
                World.Click(World.ById<Button>(p, "Signatures.Delete")); await World.SettleAsync(80);
                suite.Check(Dialog.Asked.Count == 1 && (await store.SignaturesAsync(default)).Any(x => x.Id == id), "Delete asks first, and Cancel keeps the signature");
                answer = 0; World.Click(World.ById<Button>(p, "Signatures.Delete")); await World.UntilAsync(() => s.Current != null && s.Current.Id != id, "the deletion");
            }
            finally { Dialog.Answer = null; }
            suite.Check((await store.SignaturesAsync(default)).All(x => x.Id != id), "confirming deletes it");
            suite.Equal("No signature|No signature", string.Join("|", new[] { s.ForNew, s.ForReply }.Select(b => (string)((ComboBoxItem)b.SelectedItem).Content)), "the defaults fall back to No signature");
            await p.CloseAsync("Cancel"); var saved = Settings.Load(w.Settings());
            suite.Check(w.Desk.Pref.SignedBy("practice", Post.Sam) == new SignatureDefaults() && saved.SignedBy("practice", Post.Sam) == new SignatureDefaults(), "deleting the default clears it for good, even after Cancel");
            old = main.Compose; await w.Desk.ComposeAsync(main, ComposeMode.New, null, Post.Sam); c = await main.ComposedAsync(old);
            suite.Check(!(await c.Editor.HtmlAsync()).Contains("data-signature", StringComparison.Ordinal), "and the next message has none");
        }
    }
}

static class ComposeOwner { public static FrameWindow Window(this ComposeView view) => (FrameWindow)System.Windows.Window.GetWindow(view)!; }
