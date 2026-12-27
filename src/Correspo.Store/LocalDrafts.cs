namespace Correspo;

/// <summary>
/// A current copy of the draft store. A list asked for after a save always waits for that save to be read, so it never shows
/// the state before it. Saves that arrive during a read share the next one.
/// </summary>
internal sealed class LocalDrafts : IDisposable
{
    readonly IDraftStore? store;
    readonly IMessageFormats formats;
    readonly Action<MailboxChange> changed;
    readonly CancellationTokenSource stopping = new();
    readonly object gate = new();
    Task<DraftSet> current = Task.FromResult(DraftSet.Empty);
    bool queued;

    public LocalDrafts(IDraftStore? store, IMessageFormats formats, Action<MailboxChange> changed)
    {
        (this.store, this.formats, this.changed) = (store, formats, changed);
        if (store == null) return;
        store.Changed += OnChanged;
        OnChanged(Guid.Empty);
    }

    public Task<DraftSet> CurrentAsync(CancellationToken cancel) { lock (gate) return current.WaitAsync(cancel); }

    void OnChanged(Guid id)
    {
        lock (gate)
        {
            if (queued || stopping.IsCancellationRequested) return;
            queued = true;
            var previous = current;
            current = Task.Run(() => LoadAsync(previous));
        }
    }

    async Task<DraftSet> LoadAsync(Task<DraftSet> previous)
    {
        var before = await previous.ConfigureAwait(false);
        lock (gate) queued = false;
        DraftSet after;
        try
        {
            var known = before.Items.ToDictionary(d => d.Draft.Id);
            var drafts = await store!.AllAsync(stopping.Token).ConfigureAwait(false);
            after = new(drafts.Where(d => d.State != DraftState.Sent)
                .Select(d => known.TryGetValue(d.Id, out var same) && same.Draft.Html == d.Html ? (d, same.Text) : (d, formats.PlainText(d.Html))).ToArray(), false) { Online = (await store.OnlineAsync(stopping.Token).ConfigureAwait(false)).ToHashSet() };
        }
        catch (Exception) { return before with { Failed = true }; }

        var delta = new Delta { Aspects = MailboxAspect.Drafts | MailboxAspect.Subjects };
        var old = before.Items.ToDictionary(d => Key(d.Draft), d => d.Draft);
        foreach (var (draft, _) in after.Items)
            if (!old.Remove(Key(draft), out var was)) delta.Add(Key(draft));
            else if (was.Revision != draft.Revision || was.State != draft.State || was.Problem != draft.Problem) delta.Update(Key(draft));
        foreach (var key in old.Keys) delta.Remove(key);
        // A copy that begins or ceases to belong to a draft of this PC leaves the lists or comes back to them.
        foreach (var key in before.Online.Except(after.Online).Concat(after.Online.Except(before.Online))) delta.Update(key);
        if (delta.TouchesMessages) changed(delta.ToChange());
        return after;
    }

    static MessageKey Key(Draft draft) => MessageKey.ForDraft(draft.Account, draft.Id);

    public async Task<(MessageContent Content, Draft Draft)> ContentAsync(MessageKey key, CancellationToken cancel)
    {
        var draft = store == null ? null : await store.GetAsync(key.DraftId, cancel).ConfigureAwait(false);
        if (draft == null) throw new MailException(MailError.NotFound, "This draft no longer exists.");
        return (new MessageContent
        {
            Key = key, Native = draft.Format, Html = draft.Html, Text = formats.PlainText(draft.Html),
            Attachments = draft.Attachments.Select(a => new AttachmentInfo(a.Id, a.Name, a.ContentType, a.Size, a.Inline, a.ContentId, a.Kind, a.Url)).ToArray(),
        }, draft);
    }

    public async Task<byte[]> AttachmentAsync(MessageKey key, string id, CancellationToken cancel)
    {
        var (_, draft) = await ContentAsync(key, cancel).ConfigureAwait(false);
        var attachment = draft.Attachments.FirstOrDefault(a => a.Id == id) ?? throw new MailException(MailError.NotFound, "This attachment is no longer on the draft.");
        return await store!.ReadAsync(attachment, cancel).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (store != null) store.Changed -= OnChanged;
        lock (gate) stopping.Cancel();
    }
}
