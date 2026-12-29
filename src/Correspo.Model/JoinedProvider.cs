namespace Correspo;

/// <summary>
/// Several mail services as one, so that one index, one Outbox and one calendar hold the mail of all of a person's accounts. Everything that names an account goes to the service of that account.
/// One that is offline, or that wants a new sign-in, holds up nothing but its own mail.
/// </summary>
public sealed class JoinedProvider : IMailProvider, IDirectory, IProfile, IRecall, IAutomaticReplies, IMailRules, ICalendar
{
    /// <param name="Account">The account this service was opened for. It answers for others too where it lists them, such as shared mailboxes.</param>
    public sealed record Part(string Account, IMailProvider Provider);
    readonly Part[] parts;
    readonly Action<Connection>[] heard;
    volatile IReadOnlyDictionary<string, IMailProvider> owners;

    public JoinedProvider(IReadOnlyList<Part> parts)
    {
        ArgumentOutOfRangeException.ThrowIfZero(parts.Count);
        this.parts = [.. parts]; owners = parts.ToDictionary(p => p.Account, p => p.Provider);
        var all = parts.Select(p => p.Provider.Info).ToArray();
        Info = new("joined", all.Select(i => i.Name).Distinct().Count() == 1 ? all[0].Name : "Your mail services", all.Any(i => i.Live), all.Aggregate(Capability.None, (c, i) => c | i.Capabilities));
        heard = [.. parts.Select(p => (Action<Connection>)(_ => ConnectionChanged?.Invoke(Connection)))];
        for (int i = 0; i < this.parts.Length; i++) { this.parts[i].Provider.ConnectionChanged += heard[i]; this.parts[i].Provider.Changed += Forward; }
    }
    void Forward(string account) => Changed?.Invoke(account);

    /// <summary>What at least one of them can do. <see cref="InfoOf"/> says it for one account.</summary>
    public ProviderInfo Info { get; }
    /// <summary>Online as soon as one of them is. Only when none is does the best of the reasons count.</summary>
    public Connection Connection => parts.Select(p => p.Provider.Connection).MinBy(c => c switch { Connection.Online => 0, Connection.Connecting => 1, Connection.SignInRequired => 2, Connection.Offline => 3, _ => 4 });
    public event Action<Connection>? ConnectionChanged;
    public event Action<string>? Changed;
    public ProviderInfo InfoOf(string account) => owners.GetValueOrDefault(account)?.Info ?? Info;
    public Connection ConnectionOf(string account) => owners.GetValueOrDefault(account)?.Connection ?? Connection;
    public IMailProvider ServiceOf(string account) => owners.GetValueOrDefault(account) ?? this;
    IMailProvider Of(string account) => owners.GetValueOrDefault(account) ?? throw new MailException(MailError.NotFound, "This account isn't open.");
    T Of<T>(string account) where T : class => Of(account) as T ?? throw new MailException(MailError.NotSupported, $"{Of(account).Info.Name} doesn't support this.");
    T? Maybe<T>(string account) where T : class => owners.GetValueOrDefault(account) as T;
    T? Any<T>() where T : class => parts.Select(p => p.Provider).OfType<T>().FirstOrDefault();

    /// <remarks>All or none: an account that is missing from this list counts as removed, and its mail would be taken off this PC.</remarks>
    public async Task<IReadOnlyList<Account>> AccountsAsync(CancellationToken cancel)
    {
        var lists = await Task.WhenAll(parts.Select(p => p.Provider.AccountsAsync(cancel))).ConfigureAwait(false);
        for (int i = 0; i < parts.Length; i++) if (lists[i].Count == 0) throw new MailException(MailError.Offline, $"{parts[i].Provider.Info.Name} didn't list its accounts.");
        var next = new Dictionary<string, IMailProvider>(); var all = new List<Account>();
        for (int i = 0; i < parts.Length; i++) foreach (var a in lists[i]) if (next.TryAdd(a.Id, parts[i].Provider)) all.Add(a);
        owners = next; return all;
    }
    public Task<IReadOnlyList<MailFolder>> FoldersAsync(string account, CancellationToken cancel) => Of(account).FoldersAsync(account, cancel);
    public IAsyncEnumerable<SyncPage> SyncAsync(string account, string? cursor, CancellationToken cancel) => Of(account).SyncAsync(account, cursor, cancel);
    public Task<RawMessage> ContentAsync(MessageKey key, CancellationToken cancel) => Of(key.Account).ContentAsync(key, cancel);
    public Task<RawMessage> TextAsync(MessageKey key, bool awaited, CancellationToken cancel) => Of(key.Account).TextAsync(key, awaited, cancel);
    public event Action<string>? Timed { add { foreach (var p in parts) p.Provider.Timed += value; } remove { foreach (var p in parts) p.Provider.Timed -= value; } }
    public Task<byte[]> AttachmentAsync(MessageKey key, string attachmentId, CancellationToken cancel) => Of(key.Account).AttachmentAsync(key, attachmentId, cancel);
    public async Task<IReadOnlyList<ItemResult>> ApplyAsync(MailChange change, CancellationToken cancel)
    {
        var groups = change.Items.GroupBy(k => k.Account).ToArray(); if (groups.Length == 1) return await Of(groups[0].Key).ApplyAsync(change, cancel).ConfigureAwait(false);
        return [.. (await Task.WhenAll(groups.Select(OneAsync)).ConfigureAwait(false)).SelectMany(r => r)];
        // What one service refuses must not hide what another has done.
        async Task<IReadOnlyList<ItemResult>> OneAsync(IGrouping<string, MessageKey> g)
        {
            try { return await Of(g.Key).ApplyAsync(change with { Items = [.. g] }, cancel).ConfigureAwait(false); }
            catch (MailException ex) { return [.. g.Select(k => new ItemResult(k, false, ex.Error, ex.Message))]; }
        }
    }
    public Task<MailFolder> CreateFolderAsync(string account, string? parentId, string name, CancellationToken cancel) => Of(account).CreateFolderAsync(account, parentId, name, cancel);
    public Task<MailFolder> RenameFolderAsync(string account, string id, string name, CancellationToken cancel) => Of(account).RenameFolderAsync(account, id, name, cancel);
    public Task DeleteFolderAsync(string account, string id, CancellationToken cancel) => Of(account).DeleteFolderAsync(account, id, cancel);
    public Task<SubmitResult> SubmitAsync(Submission submission, CancellationToken cancel) => Of(submission.Account).SubmitAsync(submission, cancel);
    public Task<SubmissionState> SubmissionAsync(string account, string token, CancellationToken cancel) => Of(account).SubmissionAsync(account, token, cancel);
    public Task DecideAsync(string account, string token, bool went, CancellationToken cancel) => Of(account).DecideAsync(account, token, went, cancel);
    public Task<SubmissionState> ReleasedAsync(string account, string token, DateTimeOffset due, CancellationToken cancel) => Of(account).ReleasedAsync(account, token, due, cancel);
    public Task<bool> CancelDeferredAsync(string account, string token, CancellationToken cancel) => Of(account).CancelDeferredAsync(account, token, cancel);

    public Task<PersonDetails> ProfileAsync(string account, CancellationToken cancel) => Of<IProfile>(account).ProfileAsync(account, cancel);

    // Suggestions ask every account, so one without a directory has nobody and is no error.
    public Task<IReadOnlyList<Person>> FindPeopleAsync(string account, string text, int limit, CancellationToken cancel) => Maybe<IDirectory>(account)?.FindPeopleAsync(account, text, limit, cancel) ?? Task.FromResult<IReadOnlyList<Person>>([]);
    public Task<IReadOnlyList<Person>> ContactsAsync(string account, CancellationToken cancel) => Maybe<IDirectory>(account)?.ContactsAsync(account, cancel) ?? Task.FromResult<IReadOnlyList<Person>>([]);
    public Task<Person> SaveContactAsync(string account, Person person, CancellationToken cancel, Person? opened = null) => Of<IDirectory>(account).SaveContactAsync(account, person, cancel, opened);
    public Task DeleteContactAsync(string account, string id, CancellationToken cancel) => Of<IDirectory>(account).DeleteContactAsync(account, id, cancel);
    public Task<byte[]?> PictureAsync(string account, string address, CancellationToken cancel) => Maybe<IDirectory>(account)?.PictureAsync(account, address, cancel) ?? Task.FromResult<byte[]?>(null);

    public bool RecallsReadByChoice => Any<IRecall>()?.RecallsReadByChoice ?? true;
    public bool RecallReportsByMail => Any<IRecall>()?.RecallReportsByMail ?? false;
    public Task<Uri?> RecallPageAsync(MessageKey sent, CancellationToken cancel) => Maybe<IRecall>(sent.Account)?.RecallPageAsync(sent, cancel) ?? Task.FromResult<Uri?>(null);
    public Task<string?> RecallObstacleAsync(MessageKey sent, CancellationToken cancel) => Of<IRecall>(sent.Account).RecallObstacleAsync(sent, cancel);
    public Task<RecallStatus> RecallAsync(MessageKey sent, bool deleteReadCopies, CancellationToken cancel) => Of<IRecall>(sent.Account).RecallAsync(sent, deleteReadCopies, cancel);
    public Task<RecallStatus?> RecallStatusAsync(MessageKey sent, CancellationToken cancel) => Maybe<IRecall>(sent.Account)?.RecallStatusAsync(sent, cancel) ?? Task.FromResult<RecallStatus?>(null);

    public Task<AutomaticReplies> AutomaticRepliesAsync(string account, CancellationToken cancel) => Of<IAutomaticReplies>(account).AutomaticRepliesAsync(account, cancel);
    public Task<AutomaticReplies> SetAutomaticRepliesAsync(string account, AutomaticReplies value, CancellationToken cancel, AutomaticReplies? opened = null) => Of<IAutomaticReplies>(account).SetAutomaticRepliesAsync(account, value, cancel, opened);

    public Task<IReadOnlyList<MailRule>> RulesAsync(string account, CancellationToken cancel) => Of<IMailRules>(account).RulesAsync(account, cancel);
    public Task<MailRule> SaveRuleAsync(string account, MailRule rule, CancellationToken cancel, MailRule? opened = null) => Of<IMailRules>(account).SaveRuleAsync(account, rule, cancel, opened);
    public Task DeleteRuleAsync(string account, string id, CancellationToken cancel) => Of<IMailRules>(account).DeleteRuleAsync(account, id, cancel);

    public string? Meetings => Any<ICalendar>()?.Meetings;
    public MeetingAbility Abilities => Any<ICalendar>()?.Abilities ?? MeetingAbility.None;
    public long LargestFile => Any<ICalendar>()?.LargestFile ?? 0;
    public Task<IReadOnlyList<CalendarEvent>> EventsAsync(string account, DateTimeOffset from, DateTimeOffset to, CancellationToken cancel) => Maybe<ICalendar>(account)?.EventsAsync(account, from, to, cancel) ?? Task.FromResult<IReadOnlyList<CalendarEvent>>([]);
    public Task<CalendarEvent?> EventByUidAsync(string account, string uid, DateTimeOffset? occurrence, CancellationToken cancel) => Maybe<ICalendar>(account)?.EventByUidAsync(account, uid, occurrence, cancel) ?? Task.FromResult<CalendarEvent?>(null);
    public Task<CalendarEvent> SaveEventAsync(CalendarEvent value, SeriesScope scope, bool notify, CancellationToken cancel, bool onlyChanged = false, CalendarEvent? opened = null) => Of<ICalendar>(value.Account).SaveEventAsync(value, scope, notify, cancel, onlyChanged, opened);
    public Task<SeriesApart> ApartAsync(CalendarEvent series, CancellationToken cancel) => Of<ICalendar>(series.Account).ApartAsync(series, cancel);
    public Task CancelEventAsync(string account, string id, DateTimeOffset? occurrence, SeriesScope scope, bool notify, string? comment, CancellationToken cancel) => Of<ICalendar>(account).CancelEventAsync(account, id, occurrence, scope, notify, comment, cancel);
    public Task<CalendarEvent> RespondAsync(string account, string uid, DateTimeOffset? occurrence, ResponseStatus response, string? comment, bool sendResponse, (DateTimeOffset Start, DateTimeOffset End)? proposed, CancellationToken cancel) =>
        Of<ICalendar>(account).RespondAsync(account, uid, occurrence, response, comment, sendResponse, proposed, cancel);
    public Task<IReadOnlyDictionary<string, IReadOnlyList<BusySlot>>> AvailabilityAsync(string account, IReadOnlyList<string> addresses, DateTimeOffset from, DateTimeOffset to, CancellationToken cancel) => Of<ICalendar>(account).AvailabilityAsync(account, addresses, from, to, cancel);
    public Task<IReadOnlyList<EventFile>> EventFilesAsync(CalendarEvent value, CancellationToken cancel) => Of<ICalendar>(value.Account).EventFilesAsync(value, cancel);
    public Task<byte[]> EventFileAsync(CalendarEvent value, EventFile file, CancellationToken cancel) => Of<ICalendar>(value.Account).EventFileAsync(value, file, cancel);
    public Task ForwardEventAsync(CalendarEvent value, SeriesScope scope, IReadOnlyList<MailAddress> to, string? comment, CancellationToken cancel) => Of<ICalendar>(value.Account).ForwardEventAsync(value, scope, to, comment, cancel);

    public async ValueTask DisposeAsync()
    {
        for (int i = 0; i < parts.Length; i++) { parts[i].Provider.ConnectionChanged -= heard[i]; parts[i].Provider.Changed -= Forward; }
        foreach (var p in parts) await p.Provider.DisposeAsync().ConfigureAwait(false);
    }
}
