namespace Correspo.Shell;

/// <summary>Several accounts in one window: which of them is shown, and what that means for the lists around it.</summary>
public sealed partial class MainWindow
{
    readonly AccountStrip strip = new() { Visibility = Visibility.Collapsed }; Button accountsButton = null!; string? listedAccount; IReadOnlyList<AccountFace> faces = [];
    /// <summary>The account whose mail is shown, or null for all of them together.</summary>
    internal string? Viewed => place.Account;
    internal AccountStrip Accounts => strip;
    /// <summary>Below this width the mail needs the room more than the accounts do.</summary>
    const double LeastForAccounts = 800;

    void BuildAccounts()
    {
        accountsButton = IconButton("Hide accounts", AccountStrip.Icon(), () => { Pref.AccountsHidden = !Pref.AccountsHidden; Desk.SavePreferences(); ShowAccounts(); }).Id("Nav.Accounts"); accountsButton.Visibility = Visibility.Collapsed;
        strip.Chosen += id => { ShowCalendar(false); _ = ChooseAccountAsync(id); }; strip.Adding += () => SignInWindow.Open(this);
        strip.Menu = id =>
        [
            Option("New mail from this account", () => _ = Desk.ComposeAsync(this, ComposeMode.New, null, id), icon: Symbol(Icons.Edit)).Id("Account.New"),
            Option("Rename…", () => RenameAccount(id)).Id("Account.Rename"), new Separator(),
            Option("Account settings…", () => Preferences.Open(this, Preferences.Accounts)).Id("Account.Settings")
        ];
        Root.SizeChanged += (_, _) => ShowAccounts();
    }
    /// <summary>One account needs no strip and no button. From the second on both are there, and the button hides and shows the strip.</summary>
    void ShowAccounts()
    {
        if (!Desk.Connected || accountsButton == null) return;
        faces = AccountFace.Of(Desk.Work.Mailbox.Accounts, Pref); bool several = faces.Count > 1;
        bool button = several && !InCalendar; if (accountsButton.IsVisible != button || accountsButton.Visibility == Visibility.Visible != button) { accountsButton.Show(button); Refit(); }
        strip.Show(button && !Pref.AccountsHidden && Root.ActualWidth >= LeastForAccounts); string hint = Pref.AccountsHidden ? "Show accounts" : "Hide accounts"; accountsButton.Named(hint).ToolTip = hint;
        if (several) strip.Show(faces, place.Account);
        queryHint.Text = place.Account is { } id && faces.FirstOrDefault(f => f.Id == id) is { } one ? "Search " + one.Label : "Search all mail";
    }
    /// <summary>Lists like Unread stay what they are and change over to the account. A subject, a folder or a search belongs to where it was opened, so the account's latest mail follows it.</summary>
    internal async Task ChooseAccountAsync(string? id)
    {
        if (id == place.Account && active == null) return;
        bool general = place.Scope.Kind is ScopeKind.Latest or ScopeKind.Unread or ScopeKind.Flagged or ScopeKind.Drafts or ScopeKind.Sent;
        await NavigateAsync(new Place(general ? place.Scope : ListScope.Latest, general ? place.Filter : BoxFilter.All, Account: id), elsewhere: true);
    }
    /// <summary>What stands around the list follows when another account is shown, also by Back and Forward.</summary>
    void FollowAccount() { ShowAccounts(); if (listedAccount == place.Account) return; listedAccount = place.Account; ShowFolders(); _ = LoadSubjectsAsync(true); }
    /// <summary>The accounts that are shown: one with the shared mailboxes reached through it, or all.</summary>
    IReadOnlyList<Account> Around => place.Account is { } id ? Account.Around(Desk.Work.Mailbox.Accounts, id) : Desk.Work.Mailbox.Accounts;
    /// <summary>Which account a row belongs to is said only where rows of several stand in one list.</summary>
    IReadOnlyDictionary<string, AccountFace>? Owners()
    {
        if (place.Account != null || faces.Count < 2 || !Desk.Connected) return null;
        var all = Desk.Work.Mailbox.Accounts; return all.Select(a => (a.Id, Face: faces.FirstOrDefault(f => f.Id == Account.OwnerOf(all, a)?.Id))).Where(a => a.Face != null).ToDictionary(a => a.Id, a => a.Face!);
    }
    void RenameAccount(string id)
    {
        if (faces.FirstOrDefault(f => f.Id == id) is not { } face) return;
        if (Dialog.Prompt(this, "Rename account", "Name in Correspo", face.Label, "Rename", t => t.Trim().Length == 0 ? "Enter a name." : t.Trim().Length > 24 ? "Use up to 24 characters." : null)?.Trim() is not { } name) return;
        Pref.AccountNames[id] = name; Desk.SavePreferences(); ShowAccounts(); list.SetValue(MessageRowView.LookProperty, Look());
    }
    /// <summary>Unread mail of each account, counted the way its Unread list counts.</summary>
    async Task CountAccountsAsync()
    {
        if (faces.Count < 2) return;
        var work = Desk.Work;
        foreach (var f in faces.ToArray())
        {
            int n = (await work.Mailbox.ListAsync(new ListScope(ScopeKind.Unread, f.Id), BoxFilter.All, work.Life)).Rows.Count(m => m.Header.Unread); if (work != Desk.Work) return;
            strip.Count(f.Id, n == 0 ? "" : n > 99 ? "99+" : n.ToString("N0"));
        }
    }
    static ListScope In(ListScope scope, string? account) => account == null || scope.Kind == ScopeKind.Folder ? scope : scope with { Account = account };
}
