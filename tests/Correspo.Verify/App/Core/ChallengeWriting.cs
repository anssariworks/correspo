using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Correspo.Controlled;
using Correspo.Outgoing;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>Quick hands: acting while a search, a paste, a file or another message is still on its way.</summary>
sealed class HurriedWriting : IChecks
{
    public string Area => "Writing in a hurry";
    public int Minimum => 12;
    public int Order => 18;

    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    static Task StartPasteAsync(ComposeView v, string words) => v.Editor.CoreWebView2!.ExecuteScriptAsync($$"""
        (() => { const d = new DataTransfer(); d.setData('text/html', '<p>{{words}}</p>'); d.setData('text/plain', '{{words}}');
          document.querySelector('[contenteditable]').dispatchEvent(new ClipboardEvent('paste', { clipboardData: d, bubbles: true, cancelable: true })); })()
        """);

    public async Task RunAsync(Suite suite)
    {
        await using var w = await World.OpenAsync(suite, "hurry", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync(); var work = w.Desk.Work;

        // ---- Attach pressed again and again while the search is still looking ----
        var v = await main.WriteAsync("Right email"); await Writing.MenuAsync(World.ById<Button>(v, "Compose.Options"), "Attach an email…");
        Dialog? Picker() => main.OwnedWindows.OfType<Dialog>().FirstOrDefault(d => d.Title == "Attach an email"); await World.UntilAsync(() => Picker() is { IsLoaded: true }, "the picker"); var pick = Picker()!;
        var list = World.ById<ListBox>(pick, "Pick.List"); await World.UntilAsync(() => list.Items.Count > 5, "the latest mail"); var attach = World.ById<Button>(pick, "Dialog.Attach");
        MailAddress From() => ((MessageRow)((ListBoxItem)list.SelectedItem).Tag).Header.From; suite.Check(From().Address != Mail.Leen, "the latest email isn't the one that is wanted");
        World.ById<TextBox>(pick, "Pick.Query").Text = "from:leen qasim"; string taken = "";
        while (pick.IsVisible) { if (list.SelectedItem != null) taken = From().Address; World.Click(attach); await Task.Yield(); await main.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background); }
        suite.Equal(Mail.Leen, taken, "Attach waits for the search and takes the email that was looked for"); await World.UntilAsync(() => v.Files.Items.Count == 1, "the email"); await w.Desk.DiscardAsync(v.Id);

        // ---- A long paste is part of the message ----
        foreach (bool send in new[] { true, false })
        {
            string subject = send ? "Pasted and sent" : "Pasted and closed"; v = await main.WriteAsync(subject); var id = v.Id; var clean = v.Editor.CleanPaste!; using var gate = new ManualResetEventSlim();
            v.Editor.CleanPaste = html => { gate.Wait((int)(8000 * Suite.Patience)); return clean(html); }; await StartPasteAsync(v, "Long clause"); await World.UntilAsync(() => v.Editor.Pasting, "the paste");
            World.Click(send ? v.SendButton : World.ById<Button>(v, "Compose.Close")); await World.SettleAsync(500);
            suite.Check(main.Compose == v && w.State(id) == null && w.Received(Mail.Dana, subject).Count == 0, $"{(send ? "Send" : "closing")} waits for a paste that is still being prepared"); gate.Set();
            if (send) await World.UntilAsync(() => w.Received(Mail.Dana, subject).Count == 1, "the delivery", 20); else await World.UntilAsync(() => main.Drafts.All(d => d.Id != id), "the close");
            string text = send ? w.Received(Mail.Dana, subject).Single().Mime.HtmlBody ?? "" : (await work.Drafts.GetAsync(id, default))?.Html ?? ""; suite.Check(text.Contains("Long clause", StringComparison.Ordinal), $"and the pasted text is in the {(send ? "message" : "draft")}", text);
        }

        // ---- Escape and the colours, which leave the keyboard in the text ----
        v = await main.WriteAsync("Colours"); var draft = v.Id;
        // The table grid opens from More since the tools were laid out as in Outlook. The colours still have a button of their own.
        foreach (var (button, entry, shows) in new[] { ("Format.Color", "", "More colours…"), ("Compose.Options", "Table…", "Insert table") })
        {
            bool Shown() => PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<FrameworkElement>().Any(r => r.IsVisible && r is not Window && World.All<TextBlock>(r).Any(t => t.Text == shows));
            if (entry == "") World.Click(World.ById<Button>(v, button)); else await Writing.MenuAsync(World.ById<Button>(v, button), entry);
            await World.UntilAsync(Shown, shows); bool took = v.Press(Key.Escape, 0); await World.SettleAsync(200);
            suite.Check(took && !Shown() && main.Compose == v, $"Escape closes “{shows}” and leaves the message open");
        }
        await w.Desk.DiscardAsync(draft);

        // ---- Pictures that were deleted from the text ----
        var last = main.Compose; string gone = "";
        await w.Desk.ComposeAsync(main, ComposeMode.New, null, Mail.Sam, adjust: async d =>
        {
            var removed = await work.Drafts.AttachBytesAsync("removed.png", "image/png", [.. Png, 0], true, "removed@brand.example", default); gone = removed.Sha256;
            return d with { To = [new("", Mail.Dana)], Subject = "One picture left", Html = "<div>Logo <img src=\"cid:kept@brand.example\" alt=\"\"></div>", Attachments = [await work.Drafts.AttachBytesAsync("kept.png", "image/png", Png, true, "kept@brand.example", default), removed] };
        });
        v = await main.ComposerAsync(last); await v.Editor.TypeAsync("See the "); await v.SaveAsync(); File.Delete(Directory.GetFiles(work.Root, gone, SearchOption.AllDirectories).Single());
        await v.Editor.ScriptAsync("(() => { const i = document.querySelector('[contenteditable] img'), r = document.createRange(); r.selectNode(i); getSelection().removeAllRanges(); getSelection().addRange(r); })()"); await v.Editor.InsertHtmlAsync("instead"); await World.SettleAsync(); await v.SaveAsync();
        bool without = !v.Draft!.Html.Contains("cid:kept", StringComparison.Ordinal); await v.Editor.ExecAsync(Correspo.Surface.EditorCommand.Undo); await World.SettleAsync(); await v.SaveAsync();
        suite.Check(without && Uri.UnescapeDataString(v.Draft!.Html).Contains("cid:kept", StringComparison.Ordinal), "Undo brings a deleted picture back, also after a save", v.Draft.Html);
        var number = v.Id; World.Click(v.SendButton); await World.UntilAsync(() => w.State(number) == DraftState.Failed || w.Received(Mail.Dana, "One picture left").Count == 1, "the send", 20);
        suite.Check(w.Received(Mail.Dana, "One picture left") is [var m] && m.Mime.BodyParts.OfType<MimeKit.MimePart>().Where(p => p.ContentType.MediaType == "image").ToList() is [var p] && p.Bytes().SequenceEqual(Png), "and a picture that stays deleted can't stop the message, even when its stored copy is lost", v.Draft?.Problem);

        // ---- The keyboard reaches a waiting message ----
        w.Desk.Pref.HoldSeconds = 60; v = await main.WriteAsync("By keyboard"); number = v.Id; World.Click(v.SendButton); await World.UntilAsync(() => w.State(number) == DraftState.Queued, "the pause");
        await main.NavigateAsync(new Place(new ListScope(ScopeKind.Drafts))); await World.UntilAsync(() => main.Rows.Any(r => r.Key.IsLocalDraft && r.Key.DraftId == number), "its row"); main.List.SelectedItem = main.Row(h => h.Subject == "By keyboard", "the waiting message");
        var edit = World.ById<Button>(main, "Waiting.Edit"); await World.UntilAsync(() => edit.IsVisible, "the note"); var focused = new List<bool>();
        for (int i = 0; i < 3; i++) { main.Press(Key.F6, 0, MainWindow.PressFrom.List); await World.SettleAsync(80); focused.Add(edit.IsKeyboardFocused); }
        suite.Equal(1, focused.Count(f => f), "F6 reaches Cancel and edit and goes round from there"); await w.Desk.DiscardAsync(number);
        suite.Equal(0, World.Unhandled.Count, "no unhandled errors in a hurry");
    }
}

/// <summary>Leaving a mailbox while more keeps happening in it.</summary>
sealed class HurriedLeaving : IChecks
{
    public string Area => "Leaving in a hurry";
    public int Minimum => 12;
    public int Order => 18;

    public async Task RunAsync(Suite suite)
    {
        var asked = new List<string>(); Func<string[], int> answer = _ => throw new InvalidOperationException("An unexpected question"); Dialog.Answer = (title, options) => { asked.Add(title); return answer(options); };
        int Pick(string[] options, string wanted) => Array.IndexOf(options, wanted) is >= 0 and var i ? i : throw new InvalidOperationException("No answer called " + wanted);
        var gate = new TaskCompletionSource(); ComposeView.Slow = _ => gate.Task;
        try
        {
            await using var w = await World.OpenAsync(suite, "leaving-hurry", prefs: p => p.Theme = "Light"); var main = w.Main; await w.IndexedAsync(); var first = w.Desk.Work; string root = suite.Folder("other"), folder = suite.Folder("hurry-files");
            string Make(string name) { var p = Path.Combine(folder, name); File.WriteAllText(p, "%PDF-1.7 " + name); return p; }
            w.Desk.Opening = async kind => { var service = await Task.Run(() => PracticeWorld.CreateAsync(Path.Combine(root, "service"), w.Clock)); return await Task.Run(() => Workspace.OpenAsync(root, kind, service, service.Connect(), w.Clock, default)); };
            async Task<Guid> Hold(string subject) { w.Desk.Pref.HoldSeconds = 60; var v = await main.WriteAsync(subject); var id = v.Id; World.Click(v.SendButton); await World.UntilAsync(() => w.State(id) == DraftState.Queued && main.Drafts.All(d => d.Id != id), "the pause"); return id; }

            // Changing the mind while a mailbox change waits.
            var held = await Hold("Held back"); answer = o => Pick(o, asked.Count == 1 ? "Wait and send" : "Stay in this mailbox"); var switching = main.SwitchAsync("other"); await World.UntilAsync(() => asked.Count == 1, "the question", 30); await World.SettleAsync(200);
            suite.Check(Writing.Words(main).Contains("Choose it again to choose something else.", StringComparison.Ordinal), "waiting for a mailbox change says how to change your mind"); await main.SwitchAsync("other"); await Task.WhenAny(switching, Task.Delay(3000));
            suite.Check(asked.Count == 2 && switching.IsCompleted && w.Desk.Work == first && w.State(held) == DraftState.Queued, "choosing the mailbox again brings the question back", string.Join(" | ", asked)); await w.Desk.DiscardAsync(held); await World.UntilAsync(() => switching.IsCompleted, "the switch to end", 70);

            // A second message is sent while closing waits for the first.
            asked.Clear(); held = await Hold("Leaves first"); var b = await main.WriteAsync("Sent meanwhile"); var id = b.Id; answer = o => Pick(o, asked.Count == 1 ? "Wait and send" : "Keep Correspo open"); var closing = main.CloseAsync(); await World.UntilAsync(() => asked.Count == 1, "the question");
            _ = b.AttachAsync([Make("late.pdf")]); World.Click(b.SendButton); await World.SettleAsync(100); await w.Desk.DiscardAsync(held); await World.SettleAsync(500); suite.Check(!closing.IsCompleted && w.State(id) == null, "closing waits for a message whose file is still coming"); gate.SetResult();
            bool gone = await closing; suite.Check(!gone && asked.Count == 2 && w.State(id) == DraftState.Queued && main.IsVisible, "and then asks about that message too", $"{gone}, {string.Join(" | ", asked)}, {w.State(id)}"); await w.Desk.DiscardAsync(id); w.Desk.Pref.HoldSeconds = 0;

            // A file that never comes doesn't keep the window open for ever.
            asked.Clear(); answer = _ => throw new InvalidOperationException("Nothing to ask"); gate = new(); b = await main.WriteAsync("Endless file"); id = b.Id; _ = b.AttachAsync([Make("endless.pdf")]); World.Click(World.ById<Button>(main, "Tab.Mail")); await World.SettleAsync(100);
            closing = main.CloseAsync(); var stop = World.ById<Button>(main, "Status.Action"); string Status() => World.ById<TextBlock>(main, "Status").Text; await World.UntilAsync(() => Status().Contains("endless.pdf", StringComparison.Ordinal), "the notice"); await World.SettleAsync(100);
            suite.Check(!closing.IsCompleted && stop.IsVisible && Writing.Words(stop) == "Stop", "closing names the file it waits for and offers to stop it", Status()); await Writing.BothAsync(suite, w, main, "closing-waits");
            w.Desk.Say("Something else"); suite.Check(!await main.CloseAsync() && Status().Contains("endless.pdf", StringComparison.Ordinal) && stop.IsVisible, "a second attempt says it again", Status());
            World.Click(stop); await World.UntilAsync(() => closing.IsCompleted, "the close", 5); suite.Check(await closing, "Stop lets the window close"); main.Close();
            using (var store = new DraftStore(Path.Combine(first.Root, "drafts"), w.Clock)) { var kept = await store.GetAsync(id, default); suite.Check(kept is { Attachments.Count: 0 } && kept.Html.Contains("Body of Endless file", StringComparison.Ordinal), "and the draft is kept with everything else"); }

            // Restarted, the sealed or closing window let nothing slip out.
            suite.Equal(0, World.Unhandled.Count, "no unhandled errors while leaving");
        }
        finally { Dialog.Answer = null; ComposeView.Slow = null; }

        await using var again = await World.OpenAsync(suite, "sealed"); await again.IndexedAsync(); var view = await again.Main.WriteAsync("Too late"); var draft = view.Id; view.Seal(true); await view.SendAsync(); await World.SettleAsync(300);
        suite.Check(again.State(draft) == null && again.Received(Mail.Dana, "Too late").Count == 0, "nothing is sent from a draft that is being let go"); view.Seal(false); World.Click(view.SendButton);
        await World.UntilAsync(() => again.Received(Mail.Dana, "Too late").Count == 1, "the delivery", 20); suite.Check(true, "and it can be sent when the window stays after all");

        // A save that comes late still goes to the mailbox the draft was written in.
        view = await again.Main.WriteAsync("Late save"); draft = view.Id; World.Click(World.ById<Button>(view, "Compose.PopOut")); await World.UntilAsync(() => again.Desk.Windows.OfType<DraftWindow>().Any(d => d.Compose.Ready), "the window"); view = again.Desk.Windows.OfType<DraftWindow>().Single().Compose;
        var own = again.Desk.Work; string beside = suite.Folder("beside"); var next = await Task.Run(async () => { var service = await PracticeWorld.CreateAsync(Path.Combine(beside, "service"), again.Clock); return await Workspace.OpenAsync(beside, "other", service, service.Connect(), again.Clock, default); });
        await view.Editor.TypeAsync("Last words. "); again.Desk.Attach(next); await view.KeepAsync(); suite.Check((await own.Drafts.GetAsync(draft, default))!.Html.Contains("Last words.", StringComparison.Ordinal) && (await next.Drafts.AllAsync(default)).Count == 0, "a late save reaches the mailbox the draft was written in, never the next one");
        again.Desk.Attach(own); await again.Main.Ready; await next.DisposeAsync(); await World.SettleAsync(500);
    }
}
