using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using MimeKit;

namespace Correspo.Controlled;

/// <summary>One client's connection. Several can be open on the same mailbox, and each sees what the others do.</summary>
sealed class Session(ControlledService service, string[] accounts) : IMailProvider, IDirectory, IRecall, IAutomaticReplies, IMailRules, ICalendar, IDraftFolder
{
    readonly ConcurrentDictionary<string, long> seen = [];
    readonly Lock state = new();
    Connection reported = service.Faults.Connection;
    volatile bool closed;

    public IReadOnlyList<string> Accounts => accounts;
    internal long? Seen(string account) => seen.TryGetValue(account, out var change) ? change : null;

    public ProviderInfo Info => service.Faults.ReadOnly
        ? new(service.Id, "Practice mailbox", false, Capability.Read | Capability.Directory, "This practice mailbox is read-only at the moment.")
        : new(service.Id, "Practice mailbox", false, Capability.All);
    public Connection Connection => service.Faults.Connection;
    public event Action<Connection>? ConnectionChanged;
    public event Action<string>? Changed;

    internal void RaiseChanged(string account)
    {
        if (!closed && Connection == Connection.Online) Raise(Changed, account);
    }

    internal void CheckConnection()
    {
        var now = Connection;
        lock (state)
        {
            if (closed || now == reported) return;
            reported = now;
        }
        Raise(ConnectionChanged, now);
        // Changes made meanwhile weren't announced, so a client that comes back is told to look.
        if (now == Connection.Online) foreach (var account in accounts) Raise(Changed, account);
    }

    /// <summary>A subscriber's mistake must not turn an accepted submission into an error, or keep others from hearing.</summary>
    static void Raise<T>(Action<T>? handlers, T value)
    {
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
            try { handler(value); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError("A mailbox event handler failed: " + ex.GetType().Name); }
    }

    public ValueTask DisposeAsync()
    {
        closed = true;
        service.Leave(this);
        return ValueTask.CompletedTask;
    }

    async Task EnterAsync(string? account, bool write, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (account != null && !accounts.Contains(account)) throw new MailException(MailError.AccessDenied, "This session isn't connected to that mailbox.");
        await service.Faults.EnterAsync(account, write, cancel).ConfigureAwait(false);
    }

    async Task<T> ReadAsync<T>(string? account, Func<Work, T> body, CancellationToken cancel)
    {
        await EnterAsync(account, false, cancel).ConfigureAwait(false);
        return await service.ReadAsync(body, cancel).ConfigureAwait(false);
    }

    async Task<T> WriteAsync<T>(string account, Func<Work, T> body, CancellationToken cancel)
    {
        await EnterAsync(account, true, cancel).ConfigureAwait(false);
        return await service.WriteAsync(body, this, cancel).ConfigureAwait(false);
    }
    Task WriteAsync(string account, Action<Work> body, CancellationToken cancel) => WriteAsync(account, w => { body(w); return 0; }, cancel);

    // Mail

    public Task<IReadOnlyList<Account>> AccountsAsync(CancellationToken cancel) => ReadAsync<IReadOnlyList<Account>>(null, w => [.. accounts.Select(a => Mailboxes.Account(w, a))], cancel);
    public Task<IReadOnlyList<MailFolder>> FoldersAsync(string account, CancellationToken cancel) => ReadAsync<IReadOnlyList<MailFolder>>(account, w => Mailboxes.Folders(w, account), cancel);

    public async IAsyncEnumerable<SyncPage> SyncAsync(string account, string? cursor, [EnumeratorCancellation] CancellationToken cancel)
    {
        while (true)
        {
            var (page, upTo) = await ReadAsync(account, w => Sync.Next(w, account, cursor), cancel).ConfigureAwait(false);
            seen[account] = upTo;
            yield return page;
            if (!page.More) yield break;
            cursor = page.Cursor;
        }
    }

    public async Task<RawMessage> ContentAsync(MessageKey key, CancellationToken cancel)
    {
        await EnterAsync(key.Account ?? "", false, cancel).ConfigureAwait(false);
        await service.Faults.ContentAsync(key.Id ?? "", cancel).ConfigureAwait(false);
        var mime = await MimeAsync(key, cancel).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var stream = new MemoryStream(mime, false);
            using var message = MimeMessage.Load(stream, cancel);
            return new RawMessage
            {
                Mime = mime, InternetHeaders = RawHeaders.Text(mime),
                Native = message.HtmlBody != null ? BodyFormat.Html : message.BodyParts.OfType<MimeKit.Tnef.TnefPart>().Any() ? BodyFormat.RichText : BodyFormat.PlainText,
                Attachments = [.. Parsed.Parts(message.Body).Where(p => p.Id.Length > 0).Select(p => new AttachmentInfo(p.Id, p.Name, p.Entity is MimeKit.Tnef.TnefPart ? "application/octet-stream" : p.Entity.ContentType.MimeType,
                    p.Open().LongLength, p.Inline, p.Entity.ContentId, p.Entity is MessagePart ? AttachmentKind.Message : AttachmentKind.File))]
            };
        }, cancel).ConfigureAwait(false);
    }

    public async Task<byte[]> AttachmentAsync(MessageKey key, string attachmentId, CancellationToken cancel)
    {
        await EnterAsync(key.Account ?? "", false, cancel).ConfigureAwait(false);
        await service.Faults.ContentAsync(key.Id ?? "", cancel).ConfigureAwait(false);
        var mime = await MimeAsync(key, cancel).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var stream = new MemoryStream(mime, false);
            using var message = MimeMessage.Load(stream, cancel);
            return attachmentId.Length > 0 && Parsed.Parts(message.Body).FirstOrDefault(p => p.Id == attachmentId) is { } part ? part.Open()
                : throw new MailException(MailError.NotFound, "That attachment isn't part of this message.");
        }, cancel).ConfigureAwait(false);
    }

    Task<byte[]> MimeAsync(MessageKey key, CancellationToken cancel) => service.ReadAsync(w =>
        Items.Get(w, key) != null ? Items.Mime(w, key.Id) : throw new MailException(MailError.NotFound, "That message is no longer there."), cancel);

    public async Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel)
    {
        await EnterAsync(null, true, cancel).ConfigureAwait(false);
        return await service.WriteAsync<IReadOnlyList<ItemResult>>(w => [.. change.Items.Select(key => One(w, key))], this, cancel).ConfigureAwait(false);

        ItemResult One(Work w, MessageKey key) =>
            key.Account == null || !accounts.Contains(key.Account) || service.Faults.IsDenied(key.Account) ? new(key, false, MailError.AccessDenied, "You don't have access to this mailbox.")
            : key.Id != null && service.Faults.ChangeFailure(key.Id) is { } error ? new(key, false, error, "The practice mailbox was told to refuse this change.")
            : change is MailChange.Move { FolderId: var folder } && !Reachable(w, folder) || change is MailChange.Copy { FolderId: var target } && !Reachable(w, target) ? new(key, false, MailError.AccessDenied, "You don't have access to that folder.")
            : Items.Apply(w, change, key, (item, aspect) => service.Overtaken(this, item, aspect));
        bool Reachable(Work w, string folder) => Mailboxes.FolderOf(w, folder) is not { } found || (accounts.Contains(found.Account) && !service.Faults.IsDenied(found.Account));
    }

    public Task<MailFolder> CreateFolderAsync(string account, string? parentId, string name, CancellationToken cancel) => WriteAsync(account, w => Mailboxes.CreateFolder(w, account, parentId, name), cancel);
    public Task<MailFolder> RenameFolderAsync(string account, string id, string name, CancellationToken cancel) => WriteAsync(account, w => Mailboxes.RenameFolder(w, account, id, name), cancel);
    public Task DeleteFolderAsync(string account, string id, CancellationToken cancel) => WriteAsync(account, w => { Mailboxes.DeleteFolder(w, account, id); return true; }, cancel);

    public async Task<SubmitResult> SubmitAsync(Submission submission, CancellationToken cancel)
    {
        const string Silence = "The service didn't answer in time.";
        await EnterAsync(submission.Account, true, cancel).ConfigureAwait(false);
        if (service.Faults.SubmitDelay is var delay && delay > TimeSpan.Zero) await Task.Delay(delay, cancel).ConfigureAwait(false);
        var (fault, reason) = service.Faults.TakeSubmit();
        if (fault == FaultPlan.NextSubmit.Reject) return new(SubmitOutcome.Rejected, reason);
        if (fault == FaultPlan.NextSubmit.TimeOut) return new(SubmitOutcome.Unknown, Silence);
        var result = await service.WriteAsync(w => Delivery.Submit(w, submission), this, cancel).ConfigureAwait(false);
        return fault == FaultPlan.NextSubmit.LoseAcknowledgement ? new(SubmitOutcome.Unknown, Silence) : result;
    }

    public Task<SubmissionState> SubmissionAsync(string account, string token, CancellationToken cancel) => ReadAsync(account, w => Delivery.Look(w, account, token), cancel);
    public Task<bool> CancelDeferredAsync(string account, string token, CancellationToken cancel) => WriteAsync(account, w => Delivery.Cancel(w, account, token), cancel);

    public Task<(OnlineDraft? Draft, DraftFate Fate)> DraftAsync(string account, string? id, string mark, CancellationToken cancel) => ReadAsync(account, w => Items.Draft(w, account, id, mark), cancel);
    public Task<OnlineDraft> PutDraftAsync(Submission draft, string? over, CancellationToken cancel) => WriteAsync(draft.Account, w => Items.PutDraft(w, draft, over), cancel);

    // People

    public Task<IReadOnlyList<Person>> FindPeopleAsync(string account, string text, int limit, CancellationToken cancel) => ReadAsync<IReadOnlyList<Person>>(account, w => People.Search(w, account, text, limit), cancel);
    public Task<IReadOnlyList<Person>> ContactsAsync(string account, CancellationToken cancel) => ReadAsync<IReadOnlyList<Person>>(account, w => People.Contacts(w, account), cancel);
    public Task<Person> SaveContactAsync(string account, Person person, CancellationToken cancel, Person? opened = null) => WriteAsync(account, w => People.Save(w, account, person, opened), cancel);
    public Task DeleteContactAsync(string account, string id, CancellationToken cancel) => WriteAsync(account, w => People.Delete(w, account, id), cancel);
    /// <summary>Only the practice world has pictures. A service that a check filled with people of its own has none.</summary>
    public Task<byte[]?> PictureAsync(string account, string address, CancellationToken cancel) => ReadAsync(account, w => w.Meta("world") != null ? PracticeWorld.Portrait(address) : null, cancel);

    // Recall

    public Task<string?> RecallObstacleAsync(MessageKey sent, CancellationToken cancel) => ReadAsync(sent.Account, w => Recalls.Obstacle(w, sent), cancel);
    public Task<RecallStatus> RecallAsync(MessageKey sent, bool deleteReadCopies, CancellationToken cancel) => WriteAsync(sent.Account, w => Recalls.Request(w, sent, deleteReadCopies), cancel);
    public Task<RecallStatus?> RecallStatusAsync(MessageKey sent, CancellationToken cancel) => ReadAsync(sent.Account, w => Recalls.Status(w, sent), cancel);

    // Automatic replies and rules

    public Task<AutomaticReplies> AutomaticRepliesAsync(string account, CancellationToken cancel) => ReadAsync(account, w => AutomaticAnswers.Get(w, account), cancel);
    public Task<AutomaticReplies> SetAutomaticRepliesAsync(string account, AutomaticReplies value, CancellationToken cancel, AutomaticReplies? opened = null) => WriteAsync(account, w => AutomaticAnswers.Set(w, account, value, opened), cancel);
    public Task<IReadOnlyList<MailRule>> RulesAsync(string account, CancellationToken cancel) => ReadAsync<IReadOnlyList<MailRule>>(account, w => Rules.All(w, account), cancel);
    public Task<MailRule> SaveRuleAsync(string account, MailRule rule, CancellationToken cancel, MailRule? opened = null) => WriteAsync(account, w => Rules.Save(w, account, rule, opened), cancel);
    public Task DeleteRuleAsync(string account, string id, CancellationToken cancel) => WriteAsync(account, w => Rules.Delete(w, account, id), cancel);

    // Calendar

    public Task<IReadOnlyList<CalendarEvent>> EventsAsync(string account, DateTimeOffset from, DateTimeOffset to, CancellationToken cancel) => ReadAsync<IReadOnlyList<CalendarEvent>>(account, w => Calendars.Between(w, account, from, to), cancel);
    public Task<CalendarEvent?> EventByUidAsync(string account, string uid, DateTimeOffset? occurrence, CancellationToken cancel) => ReadAsync(account, w => Calendars.ByUid(w, account, uid, occurrence), cancel);
    public Task<CalendarEvent> SaveEventAsync(CalendarEvent value, SeriesScope scope, bool notify, CancellationToken cancel, bool onlyChanged = false, CalendarEvent? opened = null) => WriteAsync(value.Account, w => Calendars.Save(w, value, scope, notify, onlyChanged, opened), cancel);
    public Task<SeriesApart> ApartAsync(CalendarEvent series, CancellationToken cancel) => ReadAsync(series.Account, w => Calendars.Apart(w, series), cancel);
    public Task CancelEventAsync(string account, string id, DateTimeOffset? occurrence, SeriesScope scope, bool notify, string? comment, CancellationToken cancel) =>
        WriteAsync(account, w => Calendars.Cancel(w, account, id, occurrence, scope, notify, comment), cancel);
    public Task<CalendarEvent> RespondAsync(string account, string uid, DateTimeOffset? occurrence, ResponseStatus response, string? comment, bool sendResponse, (DateTimeOffset Start, DateTimeOffset End)? proposed, CancellationToken cancel) =>
        WriteAsync(account, w => Calendars.Respond(w, account, uid, occurrence, response, comment, sendResponse, proposed), cancel);

    public MeetingAbility Abilities => MeetingAbility.HideAttendees | MeetingAbility.RequestResponses | MeetingAbility.RefuseProposals | MeetingAbility.RefuseProposalsLater | MeetingAbility.Forward | MeetingAbility.Categories;
    /// <summary>Invitations travel as mail here, so their files share its limit.</summary>
    public long LargestFile => Delivery.MaximumSize / 4 * 3;
    public Task<IReadOnlyList<EventFile>> EventFilesAsync(CalendarEvent value, CancellationToken cancel) => ReadAsync(value.Account, w => Calendars.ByUid(w, value.Account, value.Uid, value.Occurrence)?.Files ?? [], cancel);
    public Task<byte[]> EventFileAsync(CalendarEvent value, EventFile file, CancellationToken cancel) => ReadAsync(value.Account, w => Calendars.File(w, value.Account, value.Uid, file.Id), cancel);
    public Task ForwardEventAsync(CalendarEvent value, SeriesScope scope, IReadOnlyList<MailAddress> to, string? comment, CancellationToken cancel) => WriteAsync(value.Account, w => Calendars.Forward(w, value.Account, value.Uid, scope == SeriesScope.ThisOccurrence ? value.Occurrence : null, to, comment), cancel);

    /// <summary>Colleagues only. An address outside the organisation is left out, because its calendar can't be seen.</summary>
    public Task<IReadOnlyDictionary<string, IReadOnlyList<BusySlot>>> AvailabilityAsync(string account, IReadOnlyList<string> addresses, DateTimeOffset from, DateTimeOffset to, CancellationToken cancel) =>
        ReadAsync<IReadOnlyDictionary<string, IReadOnlyList<BusySlot>>>(account, w => addresses.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(a => (Address: a, Mailbox: Mailboxes.Find(w, a))).Where(x => x.Mailbox != null && Mailboxes.Organisation(x.Mailbox) == Mailboxes.Organisation(account))
            .ToDictionary(x => x.Address, IReadOnlyList<BusySlot> (x) => Calendars.Busy(w, x.Mailbox!, from, to), StringComparer.OrdinalIgnoreCase), cancel);
}
