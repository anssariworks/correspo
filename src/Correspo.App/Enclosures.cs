using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>
/// What goes along with a message: its files and the pictures in its text, what is still on its way into it, and what didn't arrive. It stands under the tools, at the top of what is written.
/// Everything here goes into the draft's own store first. The draft only hears that something has changed, and saves it.
/// </summary>
sealed class Enclosures : Border, IDisposable
{
    readonly Desk desk; readonly FrameWindow window; readonly Workspace work; readonly MailEditorView editor;
    readonly AttachmentStrip files;
    readonly StackPanel arriving = new();
    List<DraftAttachment> attachments = [];
    /// <summary>Something on its way into the draft. Done holds the reason when it didn't arrive.</summary>
    sealed class Incoming(string name, string? doing) { public string Name => name; public string? Doing => doing; public CancellationTokenSource Stop { get; } = new(); public Task<string?> Done = Task.FromResult<string?>(null); }
    readonly List<Incoming> incoming = [];
    /// <summary>What was chosen for this email and didn't arrive. It stays on the screen until it is attached after all or its writer lets it go.</summary>
    readonly List<(string Name, string Why, Func<CancellationToken, Task>? Bring)> lost = [];
    /// <summary>What is attached before the draft was read from the disk waits for it. Otherwise the draft would come in over it, and the file would be gone without a word.</summary>
    readonly TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    bool disposed;
    /// <summary>Something here has changed and is to be saved.</summary>
    internal required Action Touch;
    /// <summary>The draft as it was last saved.</summary>
    internal required Func<Draft?> Current;
    /// <summary>The files as the draft keeps them, the pictures in its text among them.</summary>
    internal List<DraftAttachment> All { get => attachments; set => attachments = value; }
    internal List<(string Name, string Why, Func<CancellationToken, Task>? Bring)> Lost => lost;
    internal AttachmentStrip Files => files;
    /// <summary>Something is still on its way.</summary>
    internal bool Waiting => incoming.Count > 0;

    public Enclosures(Desk desk, FrameWindow window, Workspace work, MailEditorView editor)
    {
        this.desk = desk; this.window = window; this.work = work; this.editor = editor;
        files = new AttachmentStrip(desk, window) { Margin = new(Side, Space.X3, Side, Space.X3) };
        var along = new DockPanel(); along.DockIn(arriving, Dock.Bottom); along.DockIn(files); Child = along; this.Id("Compose.Enclosed");
        editor.FileLost += name => { string what = name is "" or "image.png" ? "The copied picture" : name; lost.Add((what, $"{what} could not be read, so it is not in this email.", null)); ShowArriving(); Touch!(); };
    }
    /// <summary>The draft has been read, or it couldn't be.</summary>
    internal void Opened(bool read) { if (read) loaded.TrySetResult(); else loaded.TrySetCanceled(); }
    public void Dispose() { disposed = true; StopFiles(); }

    internal void ShowFiles()
    {
        files.Show(attachments.Where(a => !a.Inline).Select(a => new AttachmentItem(a.Name, a.ContentType, a.Size, a.Kind, cancel => work.Drafts.ReadAsync(a, cancel), a.Url,
        () => { attachments.Remove(a); ShowFiles(); Touch(); }) { Prepare = () => Prepare(a) }).ToList()); Air();
    }
    void PickFiles()
    {
#if CHECKS
        if (ComposeView.Picked != null) { _ = AttachAsync(ComposeView.Picked()); return; }
#endif
        if (FilePick.Open(window, "Attach files", "All files|*.*", many: true) is { Length: > 0 } files) _ = AttachAsync(files);
    }
    /// <summary>The files opened last, then everywhere else a file can come from.</summary>
    internal Task OfferFilesAsync(FrameworkElement at)
    {
#if CHECKS
        if (ComposeView.Picked != null) { PickFiles(); return Task.CompletedTask; }
#endif
        return AttachMenu.ShowAsync(at, [.. attachments.Select(a => a.SourcePath).OfType<string>()], PickFiles, path => _ = AttachAsync([path]), MoreFilesAsync);
    }
    async Task<IReadOnlyList<Control>> MoreFilesAsync()
    {
        List<Control> more = [Option("Attach an email…", () => _ = AttachMessagesAsync(MailPicker.Ask(window, work)), icon: Symbol(Icons.Mail)).Id("Attach.Email")];
        // An answer leaves the files of the email behind. Whoever answers often wants to send one of them back.
        if (Current() is not { Source: { } source, Mode: ComposeMode.Reply or ComposeMode.ReplyAll }) return more;
        try
        {
            var load = work.Mailbox.ContentAsync(source, work.Life); if (await Task.WhenAny(load, Task.Delay(300)) != load) return more;
            var there = (await load).Attachments.Where(a => a.Listed && a.Kind != AttachmentKind.CloudLink).ToList(); if (there.Count == 0) return more;
            var under = new MenuItem { Header = "From the email you're answering", Icon = Symbol(Icons.Attach) }.Id("Attach.Answered");
            void Take(AttachmentInfo a) => _ = BringAsync(a.Name, async cancel =>
            {
                var kept = await work.Drafts.AttachBytesAsync(a.Name, a.ContentType, await work.Mailbox.AttachmentAsync(source, a.Id, cancel), false, null, cancel); cancel.ThrowIfCancellationRequested();
                if (attachments.Any(x => !x.Inline && x.Name == kept.Name && x.Sha256 == kept.Sha256)) { desk.Say(kept.Name + " is already attached."); return; }
                attachments.Add(kept with { Kind = a.Kind }); ShowFiles(); Touch();
            });
            foreach (var a in there.Take(15)) { var (glyph, colour) = MailIcons.ForFile(a.Name, a.Kind); var icon = Symbol(glyph); icon.Foreground = ColorOf(colour); var row = Option(AttachMenu.Brief(a.Name), () => Take(a), FileSize(a.Size)); row.Icon = icon; under.Items.Add(row); }
            if (there.Count > 1) { under.Items.Add(new Separator()); under.Items.Add(Option($"All {there.Count}", () => { foreach (var a in there) Take(a); }, icon: Symbol(Icons.All))); }
            more.Add(under);
        }
        catch (Exception ex) when (ex is MailException or OperationCanceledException or ObjectDisposedException) { }
        return more;
    }

    /// <summary>What an attached file is made ready with: another name, less weight. Either can be taken back.</summary>
    IEnumerable<Control> Prepare(DraftAttachment a)
    {
        if (a.Kind == AttachmentKind.CloudLink) yield break;
        yield return Option("Rename…", () => RenameFile(a)).Id("Attachment.Rename");
        if (a.Kind == AttachmentKind.File && Smaller.Can(a.Name, a.Size)) yield return Option("Compress", () => _ = ShrinkAsync(a)).Id("Attachment.Compress");
    }
    void RenameFile(DraftAttachment a)
    {
        string end = Path.GetExtension(a.Name), stem = Path.GetFileNameWithoutExtension(a.Name);
        string Whole(string typed) => typed.Trim() + (typed.Trim().EndsWith(end, StringComparison.OrdinalIgnoreCase) ? "" : end);
        if (Dialog.Prompt(window, "Rename the file", $"Name{(end.Length > 0 ? $" (without {end})" : "")}", stem, "Rename", typed => typed.Trim().Length == 0 ? "Write a name." : Shell.Files.SafeName(Whole(typed)) != Whole(typed) ? "A name can't contain \\ / : * ? \" < > |, or end in a dot." : null) is not { } typed) return;
        string name = Whole(typed); int at = attachments.IndexOf(a); if (at < 0 || name == a.Name) return;
        var made = a with { Id = Guid.NewGuid().ToString("N"), Name = name }; attachments[at] = made; ShowFiles(); Touch(); desk.Say($"Renamed to {name}. The file on your PC keeps its name.", "Undo", () => Back([a], made));
    }
    internal Task ShrinkAsync(DraftAttachment a) => ChangeAsync([a], "Compressing", async cancel =>
    {
        var bytes = await work.Drafts.ReadAsync(a, cancel); if (await Task.Run(() => Smaller.Make(a.Name, bytes, cancel), cancel) is not { } made) { desk.Say(a.Name + " is already about as small as it gets."); return null; }
        return (made.Name, made.Name == a.Name ? a.ContentType : "", made.Bytes, $"{made.Name} went from {FileSize(a.Size)} to {FileSize(made.Bytes.Length)}. The file on your PC is unchanged.");
    });
    /// <summary>Puts one file in the place of others. What was there stays in the draft's store for days, so it can come back.</summary>
    Task ChangeAsync(DraftAttachment[] old, string doing, Func<CancellationToken, Task<(string Name, string Type, byte[] Bytes, string Said)?>> make) => BringAsync(old[0].Name, async cancel =>
    {
        if (await make(cancel) is not { } m) return;
        var made = await work.Drafts.AttachBytesAsync(m.Name, m.Type, m.Bytes, false, null, cancel); cancel.ThrowIfCancellationRequested();
        int at = attachments.IndexOf(old[0]); if (at < 0) return; foreach (var a in old) attachments.Remove(a);
        attachments.Insert(Math.Min(at, attachments.Count), made); ShowFiles(); Touch(); desk.Say(m.Said, "Undo", () => Back(old, made));
    }, doing);
    void Back(DraftAttachment[] old, DraftAttachment made)
    {
        int at = attachments.IndexOf(made); if (disposed || at < 0) return;
        attachments.RemoveAt(at); attachments.InsertRange(at, old); ShowFiles(); Touch();
    }
    internal Task AttachAsync(IReadOnlyList<string> paths) => Task.WhenAll(paths.Select(path => BringAsync(Path.GetFileName(path), async cancel =>
    {
#if CHECKS
        if (ComposeView.Slow != null) await ComposeView.Slow(path).WaitAsync(cancel);
#endif
        var a = await work.Drafts.AttachFileAsync(path, cancel); cancel.ThrowIfCancellationRequested();
        if (attachments.Any(x => !x.Inline && x.Name == a.Name && x.Sha256 == a.Sha256)) { desk.Say(a.Name + " is already attached."); return; }
        bool twin = attachments.Any(x => !x.Inline && x.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase));
        attachments.Add(a); ShowFiles(); Touch();
        if (twin) desk.Say($"Two different files named {a.Name} are attached.", problem: true);
        if (Shell.Files.Blocked(a.Name)) desk.Say($"Many mail systems block files like {a.Name}.", problem: true);
    })).ToList());
    internal Task AttachMessagesAsync(IReadOnlyList<MessageRow> rows) => Task.WhenAll(rows.Where(r => !r.Key.IsLocalDraft).Select(r =>
    {
        var name = Shell.Files.Titled(r.Header.Subject, ".eml");
        return BringAsync(name, async cancel =>
        {
            var a = await work.Drafts.AttachBytesAsync(name, "message/rfc822", await desk.ExportAsync(r, cancel, work), false, null, cancel); cancel.ThrowIfCancellationRequested();
            attachments.Add(a with { Kind = AttachmentKind.Message }); ShowFiles(); Touch();
        });
    }).ToList());
    /// <summary>The picture somebody copied goes along as a file and not in the text.</summary>
    internal async Task AttachPictureAsync()
    {
        if (await WritingTools.PictureAsync() is not { } png) { desk.Say("There is no copied picture to attach.", problem: true); return; }
        bool Taken(string n) => attachments.Any(a => !a.Inline && a.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) || incoming.Any(i => i.Name == n);
        string name = "Picture.png"; for (int i = 2; Taken(name); i++) name = $"Picture {i}.png";
        await BringAsync(name, async cancel => { var a = await work.Drafts.AttachBytesAsync(name, "image/png", png, false, null, cancel); cancel.ThrowIfCancellationRequested(); attachments.Add(a); ShowFiles(); Touch(); });
    }
    internal async Task<string> InlineAsync(DroppedImage image)
    {
        string cid = Guid.NewGuid().ToString("N")[..16] + "@correspo.invalid";
        var problem = await BringAsync(image.Name, async cancel => attachments.Add(await work.Drafts.AttachBytesAsync(image.Name, image.ContentType, image.Bytes, true, cid, cancel)), inText: true);
        return problem == null ? cid : throw new MailException(MailError.Invalid, problem);
    }
    internal void PickPicture()
    {
        if (FilePick.Open(window, "Insert picture", "Pictures|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp") is not [var file]) return;
        _ = desk.Guard(async () =>
        {
            var type = Path.GetExtension(file).ToLowerInvariant() switch { ".png" => "image/png", ".gif" => "image/gif", ".bmp" => "image/bmp", ".webp" => "image/webp", _ => "image/jpeg" };
            var cid = await InlineAsync(new(Path.GetFileName(file), type, await File.ReadAllBytesAsync(file)));
            await editor.InsertHtmlAsync($"<img src=\"cid:{cid}\" alt=\"\">"); Touch();
        }, "Could not insert the picture.");
    }
    internal async Task<(byte[] Bytes, string Type)?> ImageAsync(string cid, CancellationToken cancel) =>
        attachments.FirstOrDefault(a => a.ContentId == cid) is { } a ? (await work.Drafts.ReadAsync(a, cancel), a.ContentType) : null;

    /// <summary>Takes files in one after the other, so they keep their order. One that takes a while is shown and can be stopped.</summary>
    /// <param name="doing">What happens to it, when it is in the draft already.</param>
    /// <param name="inText">It is a picture whose place is in the text, so it is seen at once that it isn't there.</param>
    Task<string?> BringAsync(string name, Func<CancellationToken, Task> bring, string? doing = null, bool inText = false)
    {
        var item = new Incoming(name, doing); var before = incoming.LastOrDefault()?.Done; incoming.Add(item);
        _ = RevealAsync(); return item.Done = RunAsync();
        async Task RevealAsync() { await Task.Delay(250); if (incoming.Contains(item)) ShowArriving(); }
        async Task<string?> RunAsync()
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(item.Stop.Token, work.Life);
            try
            {
                if (!loaded.Task.IsCompletedSuccessfully) await loaded.Task.WaitAsync(stop.Token); if (before != null) await before.WaitAsync(stop.Token);
                await bring(stop.Token).LetGo().WaitAsync(stop.Token); if (doing == null) lost.RemoveAll(l => l.Name == name); return null;
            }
            catch (Exception ex)
            {
                bool stopped = ex is OperationCanceledException; if (!stopped && ex is not MailException) desk.Record(ex);
                string why = doing != null ? $"{name} stays as it was. {(stopped ? "" : Desk.Explain(ex))}".Trim() : stopped ? name + " was not attached." : $"Could not attach {name}. {Desk.Explain(ex)}";
                if (!stopped && doing == null && !inText) { lost.RemoveAll(l => l.Name == name); lost.Add((name, why, bring)); Touch(); }
                else if (!disposed && !work.Life.IsCancellationRequested) desk.Say(why, problem: !stopped);
                return doing != null ? null : why;
            }
            finally { incoming.Remove(item); if (arriving.Children.Count > 0 || lost.Count > 0) ShowArriving(); }
        }
    }
    internal void ShowArriving()
    {
        arriving.Children.Clear();
        foreach (var l in lost.ToArray()) 
        {
            (string, Action) leave = ("Leave it out", () => { lost.Remove(l); ShowArriving(); Touch(); });
            arriving.Children.Add(ReaderView.Bar("\uE7BA", l.Why, true, l.Bring is { } bring ? [("Try again", () => { lost.Remove(l); ShowArriving(); _ = BringAsync(l.Name, bring); }), leave] : [leave]));
        }
        foreach (var i in incoming) arriving.Children.Add(ReaderView.Bar("\uE723", $"{i.Doing ?? "Attaching"} {i.Name}…", false, ("Stop", i.Stop.Cancel)));
        Air();
    }
    /// <summary>Names the file that everything waits for, with a way to do without it.</summary>
    internal void TellWaiting() { if (incoming.Count > 0) desk.Say($"Waiting for {incoming[0].Name} to be attached…", "Stop", StopFiles); }
    internal void StopFiles() { foreach (var i in incoming.ToArray()) i.Stop.Cancel(); }
    /// <summary>Waits for everything that is still being attached and returns what didn't arrive.</summary>
    internal async Task<List<string>> FilesAsync()
    {
        var missing = new List<string>(); if (incoming.Count == 0 && !editor.Pasting) return missing;
        while (incoming.Count > 0 || editor.Pasting)
            if (incoming.Count == 0) await Task.Delay(20); else if (await incoming[0].Done is { } why) missing.Add(why);
        // A picture is put into the text right after its file has arrived.
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        return missing;
    }

    // ---- Its place ---------------------------------------------------------------------------------------------------

    const double Side = ComposeView.Side;
    internal void Room(double free) => files.Most = free;
    /// <summary>The tools stand in the one row of a low window.</summary>
    internal bool Low { get; set { field = value; Air(); } }
    /// <summary>Its height, reckoned with the usual air around the files, or a window between the two would never settle.</summary>
    internal double Usual => ActualHeight + (Low ? (Space.X3 - Space.X2) * Airs : 0);
    int Airs => (files.IsVisible ? 2 : 0) + (arriving.Children.Count == 0 ? 0 : files.IsVisible ? 1 : 2);
    /// <summary>The files keep the same distance to the tools above them and to the text below. In a low window it is smaller, because the text needs its three lines.</summary>
    void Air()
    {
        double air = Low ? Space.X2 : Space.X3; files.Margin = new(Side, air, Side, air);
        foreach (FrameworkElement bar in arriving.Children) bar.Margin = new(Side, bar != arriving.Children[0] ? Space.X2 : files.IsVisible ? 0 : air, Side, bar == arriving.Children[^1] ? air : 0);
    }
}
