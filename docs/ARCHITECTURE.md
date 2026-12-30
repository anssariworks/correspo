# Correspo architecture

Correspo is a native Windows desktop mail client in C# on .NET 10. The shell is WPF, the reader and composer use WebView2, and the local index is SQLite.

## Modules

| Project | Owns | May reference |
|---|---|---|
| `Correspo.Model` | Records and interfaces only. No packages. | nothing |
| `Correspo.Formats` | MIME, TNEF, RTF, HTML sanitising, rendering, quoting, paste clean-up. Implements `IMessageFormats`. | Model |
| `Correspo.Store` | Local index per provider, sync, subject folders, search, optimistic changes, suggested words. Implements `IMailbox` and `IPhrases`. | Model |
| `Correspo.Outgoing` | Durable drafts, attachment blobs, signatures, reply planning, outbox. Implements `IDraftStore`, `IReplyPlanner`, `IOutbox`. | Model |
| `Correspo.Controlled` | A complete fictional mail service on local disk. Implements `IMailProvider` and every optional provider interface. | Model |
| `Correspo.Live` | Read-only bridge to classic Outlook. Implements `IMailProvider`. | Model |
| `Correspo.SignIn` | The list of accounts, sign-in in the browser, passwords and tokens kept encrypted by Windows, server settings of known mail services. | Model |
| `Correspo.Graph` | Microsoft 365 through Microsoft Graph: mail, sending, calendar, people, rules, automatic replies, profile. Implements `IMailProvider` and the optional interfaces Graph has an answer for: `GraphProvider` holds the mail, `GraphProviderParts.cs` passes the rest on and watches the calendar. | Model, Formats |
| `Correspo.Imap` | Gmail and every other mailbox with IMAP and SMTP, on MailKit. Implements `IMailProvider`. | Model, Formats |
| `Correspo.Surface` | WebView2 reader and editor controls. | Model |
| `Correspo.App` | WPF shell, commands, navigation, dialogs, preferences. The only composition root. | all |
| `tests/Correspo.Verify` | The regression suite. Never shipped. | all |

Modules talk through `Correspo.Model`. Only `Correspo.App` and the test suite construct concrete classes.

## Rules that hold everywhere

1. **Exact identity.** A `MessageKey` identifies an item. A subject, position or conversation never does. Results carry the key they were loaded for, and a caller drops a result whose key is no longer current.
2. **Bcc never leaks.** It appears in the sender's own copy and in the submission envelope. It never appears in MIME, quotes, replies, logs or another recipient's data.
3. **No lost work.** Draft saves are durable before they report success. Stale revisions raise a conflict.
4. **No unverified sends.** After an uncertain submission, the outbox asks the provider about the token before any retry.
5. **The Outlook connection is read-only.** `Correspo.Live` contains no code path that writes, sends, saves, moves or marks anything. The UI derives availability from `ProviderInfo.Capabilities` and explains what is off.
6. **Test mail stays local.** `Correspo.Controlled` has no networking code and accepts only reserved domains (`.example`, `.test`, `.invalid`, `example.com`, `example.org`, `example.net`).
7. **The UI thread only draws.** Database, parsing and COM work run elsewhere and honour cancellation.
8. **Time comes from `TimeProvider`.** Tests drive the clock.
   How a time of day is written is decided in one place, `DayClock` (`Hours.cs`). It gives the program a culture of its own, the one of Windows with "HH:mm" or "h:mm tt" in it, so every "t" of .NET and WPF follows. A pattern written by hand doesn't. What is stored or sent is written with the invariant culture. Text that other people get, such as the lines over a quoted email, keeps the way of Windows. The area "Hours everywhere" opens every window with both clocks and reads every time in it.
9. **Private data stays private.** No message content, address or token in exceptions, logs or file names.
10. **A copy belongs to one account.** An email that is in several mailboxes is one row, and the user's own copy stands for it (`Accounts.cs`). A command changes only copies in that row's account.
11. **A draft belongs to one mailbox.** `ComposeView` keeps the `Workspace` it was opened with. `Desk.SwitchAsync` opens the next mailbox first, then `MainWindow.SettleAsync` saves drafts, windows and waiting mail before anything changes. Closing takes the same way.
12. **Search and refresh never replace what the user reads or writes.** The highlighted row, the email on screen and the target of the toolbar are always the same message. `Place.Apart` marks an open email that its list doesn't hold.
13. **Nothing in a message reaches the network.** A message's page can only address its own parts. `ReaderView.Welcome` decides: the preference `AutoPictures` or a trusted sender, and never Junk Email without a click. Then `Pictures.cs` downloads the pictures named in that message and serves them as parts. It is the only code that fetches anything for a message. The practice mailbox draws its own. A draft works the same way: `insert.js` swaps a picture's web address for a private one while it is on screen, `MailEditorView.WebPicture` supplies the bytes, and `HtmlAsync` gives back the original address. A picture that isn't welcome is a grey square.
14. **Receipts need an answer.** Reading or deleting never sends one. `MailChange.AnswerReceipt` does.
15. **A file is judged by the name it gets on disk**, not by the name in the message (`Files.Blocked`).
16. **One workspace is open.** It is the practice mailbox, Outlook, a single account, or all own accounts together (`Workspace.Together`) as soon as there are two. Each has a folder, an index, drafts and an outbox. The same folder is never opened twice, because two outboxes could send twice. In the common one `JoinedProvider` passes every call to the service of the item's account, and `Workspace.Can(capability, account)` is asked for that account, never for the whole. `Workspace.ChangeAsync` changes an open account in place.
17. **Passwords and tokens live in the vault only.** `Vault` encrypts them for this Windows account. No settings file, log or exception holds one. `ICredentials` hands them to a provider at the moment of use.
18. **A company signature is filled in, never edited.** `CompanySignature` knows no way to change its layout, and a draft carries it sealed.

## How an email opens

`Mailbox.LoadAsync` looks in memory, then in the index (`Kept`), then asks the service through `IMailProvider.TextAsync` for the text and the names of the files.

- **Text first.** `GraphMailText` asks for the text and the list of files in one batch. `Divided` does the same on IMAP servers, part by part. `MessageContent.Parted` says that files are fetched by the ids the service gave them. Whatever these forms can't tell faithfully is read whole, and the checks compare both ways letter by letter.
- **Pictures** come after the text. Each one is in the index once, by its content. A reply that repeats a picture repeats its Content-ID, so with the same size it is known before anything is fetched (`Kept.Mark`). More than four missing pictures come in one request, unless heavy files lie beside them.
- **Kept mail** has a room of its own and the oldest goes first. `Kept.Form` goes up when `Correspo.Formats` reads mail in a better way; older copies are then fetched again. Drafts and damaged mail aren't kept.
- **Files and web pictures** that were used once lie on this PC: `KeptFiles` in the store (by account) and `KeptPictures` in `Pictures.cs` (asked for again after a week). A server that doesn't answer is left alone for ten minutes, so it never holds up the next email.
- **Room and clearing.** `Copies` in the app divides the room from Preferences, Storage: 56 % for mail, 37 % for files, 7 % for web pictures, 1 GB in all unless the user says otherwise. `Mailbox.Copies.cs` clears. The empty file `cleared` beside the index holds the moment, and the keeper reads nothing older than that ahead again, so what was cleared comes back only when somebody opens it. The list and the search aren't copies in this sense and stay.
- **In the background** the `keeper` worker starts half a minute after the program: it gives back unused room, reads older mail again and fetches the pictures of the last two weeks. It gives way to whatever the user opens.
- **The connection** stays warm between two emails, and the sign-in is renewed ten minutes before it ends, while the old one still works.

## The writing window

`ComposeView` holds one draft: it reads it, shares the height between its parts, and has the menus, the keys and the way back through what was written. Each part has one job. What it needs from the draft is handed to it when it is made.

- `AddressLines`: From, To, Cc, Bcc, the subject and Send, how they stand and how they scroll in a low window.
- `ToolBand`: the tools for the text, where they stand and which of them go into More. `ToolSigns` draws their icons, `ToolPopups` has the sheets for colours and tables.
- `Enclosures`: the files and the pictures in the text, what is still on its way and what didn't arrive.
- `DraftSignature`: the signature a sender starts with, the one the writer picks, and what another sender changes.
- `ComposeView.Saving.cs` and `ComposeView.Sending.cs` are the same class in files of their own. Both read every field on the screen and share what is known about unsaved words, so a class would only pass all of that through.

## Less obvious places

- `Together` makes the common folder of several accounts by moving the one used last, in two steps that a crash can't break: `together.new`, then `together`. It copies the drafts of the others, and what waited there stops for the user to look at. What a service remembers (`service`) stays in the account's own folder. `Together.RemoveAsync` takes everything of one account out again.
- A browser control keeps its listeners alive after a window has closed. `MailReaderView` therefore listens to the search in a page only while somebody searches and stops on closing. "App performance" checks that a closed window leaves the memory.
- `Leisure` gives the memory .NET keeps in reserve back to Windows after a minute in which no window of Correspo was in use. It never does so while one is.
- `LaunchWindow` runs on a thread of its own, so it is there before the main window and moves while that is being made. `Cover` keeps the main window out of sight meanwhile. It stays for at least 1.65 seconds.
- Only the window's own thread may read the app's styles. A theme's styles are read from its file when they are first asked for, and WPF breaks when two threads do that at once. Two other threads make WPF objects: the launch window's, whose parts are built from the outside in and ask for no style (`Apart`, `LaunchFace`), and the one that converts rich text, for whose pieces `Palette.Pieces` keeps finished styles. The checks "Threads beside the window" watch both.
- `RefreshView` plays the chosen animation over the list and the email while mail is fetched. A click, a key or the wheel ends it, and it never covers a draft.
- `Wheel` is the only place that turns the wheel into movement. Windows' own way scrolls three lines for every report, and a touchpad sends many small ones. It reports about 125 times a second and the screen shows 120 pictures, so `Wheel` spends each report over the next 40 ms, by the time of the picture (`RenderingTime`) and not by the moment of the call. Every picture then goes equally far. It does so whether "Smooth scrolling" is on or off: the setting is about the notches of a mouse wheel. Between two reports it stays with `CompositionTarget.Rendering` for up to 150 ms, because WPF brings only half of the pictures to the screen when that is ended and begun again each time. "Scrolling evenly" plays a finger to every kind of list and measures the steps. A part without anything to scroll leaves the turn to the first part around it that can. `Wheel` walks up to find it and never raises the event again: a text box passes every turn it hears of down to its own scrolling part, and the two once went round until the program ran out of stack (`WheelChecks`).
- `AccountSetup` tries a mailbox before it stores anything. The same address is the same account, whichever way somebody signs in.
- `KnownServices` holds everything about the services that are known by name: domains, servers, the steps on their page and what a refusal means. A service is added there and gets its mark in `Marks`. `MailAccount.Brand` says which one an account is with. The facts and their sources are in `ACCOUNTS.md`.
- `AccountSetup.GooglePage` is the switch for Gmail's sign-in on Google's own page, set by `GoogleSignIn` in `Correspo.App.csproj`. It is off. The checks turn it on for that page.
- `ServerAddress.Certificate` is the certificate that a server on this PC, such as Proton Mail Bridge, showed at the sign-in. It counts only for the numbers of this PC (`MailServer.Here`), never for a name, and no other certificate is accepted there afterwards.
- `Registrations` finds the ids Correspo signs in with: first the profile's `sign-in.json`, then one beside the program. A published Correspo would bring its own. Private Microsoft accounts have an id of their own (`personal`), because a company's lets only its own people in.
- `Senders` is the live list of addresses an account may write from. Its own comes first; the others are set under Accounts, "Also send from".
- `WelcomeView` shows the introduction and the first sign-in in the main window itself. `Preferences.Welcomed` ends it for good.
- `Rows.cs` gathers subject folders with the same name under one row that opens. What tells them apart, the people, stands on the inner rows only.
- `FileSheet` lays out the files of an email together with "Save all", so that button can never have a row of its own.
- `Capability.SendLater` is there only where the service itself holds a message until its time. Everywhere else, and where `Settings.ScheduleHere` says so, the outbox holds it (`Outbox.HoldsHere`). `SendTimes` has the times on offer and everything that can be done with an email that waits. `ICalendar.Meetings` says the same about Teams links, and `IMailRules.Flags` and `SeesNoFiles` about an action and a condition that Exchange doesn't have.
- `MailRules.cs` in the model holds everything an Exchange rule can say. What a service adds that nobody here knows stays in `Unknown` as it came, is named by `RuleText` and goes back unchanged. `MailRule.Obstacle` says why a rule can't be edited.
- `RuleMatch.Fits` decides for the practice mailbox and for "Run now" (`IMailbox.FitsAsync`, over the index) whether a rule is for a message. It can answer that it doesn't know, and then the message is left alone. `RulePlan` fixes the messages before anybody agrees, so a run changes only what was counted.
- `Quoted.cs` in the store finds the emails that an answer quotes, by the references that answers carry and then by sender, time and subject. Without certainty it finds nothing.
- `PhraseBook` learns what the user keeps writing, per mailbox, in the folder `typing`. `PhraseText` decides what is never learned: quotes, signatures, numbers, links, addresses, lines about secrets, other names in a greeting. `PhraseModel` counts which word follows one to four others (n-grams with interpolation, half weight per year) and suggests only while the words to come hold together. `Unquoted` in the formats cuts the quoted emails off.
- `ReplyPlanner.Opening` makes the line where writing begins, and every paragraph after it takes after it. It is a `div`, because a `p` brings the browser's own space along. `styles.js` measures the space a paragraph really has instead of trusting its style.
- Files under a quoted email are drawn into the page (`WithFiles`). A script in a world of its own reports a press and a drag on them (`HandScript`). A sender can't forge one: the sanitiser removes `data-quoted`, and the numbers are checked against the list of files.
- Menus have frames of their own in `App.xaml` (`MenuFrame`, `MenuGroup`), because the theme's slide down in a see-through window and stutter. `Still` in `UI.cs` does the same for lists under fields.
- `LastWords` gives .NET a file for what it says when the program breaks beyond repair, `last-words.txt` in the profile. The next start takes only the names of the functions from it into `problems.log`.
- `OldPlaces` remembers the folder of what Correspo deleted, in `deleted-from.jsonl`, because no mail service says it afterwards. An email stands in it as a number. It is read only when somebody brings one back.
- A Microsoft 365 draft keeps its id when it is sent, so another device can send it between a look at it and its deletion. Drafts are deleted by way of Deleted Items, and what turns out to have been sent goes back (`SetAsideAsync` in `GraphMailChanges`).
- The editor's page tells of typing a tenth of a second after it happens (`changed`). Whoever saves calls `MailEditorView.CatchUpAsync` first, so the last words before a click count as a change too.
- `ghost.js` draws suggested words beside the draft, never in it. They become text only through one undo step. `SuggestedWords` in the app keeps the switch and forgetting alike in mailboxes that aren't open.
- `RecipientBox.Unseen` names the people Send completed by itself. `ComposeView` and `MeetingWindow` stop once for them.
- `SavedCards` is the card that says where a file was saved. It is a small window over the main one, because the browser part covers whatever WPF draws in the same place. It takes no keyboard, moves with its window and ends with its last card.
- `HiddenRecipients` takes Bcc names out of an email that is attached to another, also inside `.msg` files (`OutlookFile`) and zip files (`ZipFiles`). A file it can't read stays as it is.
- The table `enclosed` holds the names of files that a sender marked as part of the text. Microsoft doesn't count those as attachments, so `Mailbox.EncloseAsync` looks for itself when a body arrives, and once through what is kept already.
- `Account.Part` marks an online archive. It belongs to the account with the same address, so it has no place of its own in the strip of accounts and no sender.
- Keys pressed in the text belong to the text first (`MailEditorView.Wrote`). Only what it doesn't use reaches the window and its commands.
- `Program.Main` in `App.xaml.cs` runs before everything else. The installer and the updater start Correspo for a moment to announce themselves, and those starts end there, without a window or a data folder.
- `Updates` looks for newer versions and holds what Preferences, About says about them. It works only in a copy that the setup program installed (`Updates.Packed`) and that was built with an `UpdateFeed`. A waiting version is put in place by `Updates.Install` at a plain start, before any window, and never by a start through a link: the updater closes whatever runs from its folder.
- The installer's folder is `CorrespoMail`, and an update replaces it whole. `Updates.Endangers` refuses a data folder inside it.
- `InPlace.ps1` brings `dist\Correspo-win-…` up to date by writing over its files. Windows ties a taskbar pin and the icon it remembers to the file itself, so `Correspo.exe` is never removed or replaced by another file.
- `Launch.Elsewhere` keeps a second Windows session off the same profile.
- `PickerTone` only reads colours from the screen.
- `MessageList.Notice` says what a list may lack. `SyncStatus.IndexComplete` is true once only unreadable texts are left.
- After three refusals in a row, reading of message text stops until the user asks for mail again.
- `Settings.Signatures` is keyed `mailbox|account`. The two older single values exist only to be migrated.
- `CalendarWaiting.cs` lays a change over what the calendars last said (`Fetched`) until the service has answered: `Begin` shows it, `End` keeps it until the next reading or takes it back. The calendar, the meeting bar and the reminders all go through `Lay` or `Over`. A calendar that can't be reached keeps showing what it last said.
- An event window steps aside (`Leave`) once its change is on its way and comes back (`Return`) with everything in it when the service refuses.
- `MeetingDrafts.cs` keeps events that were written and not sent in `events` in the workspace folder: `<id>.json` after a crash, `<id>.draft.json` for a draft, and the folder `<id>` for its files. The service never sees them.
- `ICalendar.Abilities` says which meeting options a service has. What it hasn't is left out of the menus, not greyed.
- `CalendarBeside` is the page of one colleague. `CalendarGrid.lead` points at the user's own grid: they share the scroll position, and `OwnBand`/`Banded` keep the all-day rows equally high, so the hours stay level. The agenda is one list for everybody.
- `Drawing.cs` decides who draws. On Windows for ARM, WPF reaches the graphics chip through a translation that holds several hundred MB. Correspo therefore starts without it, takes it at the first touch, and gives it back 15 seconds after another program came to the front or after a minute without a touch. While something scrolls or is dragged it asks for the full rate of the screen (`DCompositionBoostCompositorClock`), because a screen with a dynamic rate otherwise stays at 60 Hz. `Wheel` moves once per picture.
- `Palette` colours Windows' own menus, lists and tips too: the table `menus` lays `Menu` and `MenuLine` over the keys of the Fluent theme. A new pop-up of our own takes the same two.
- `AttachmentInfo.IsLeftover` tells pictures nobody placed in the text: Outlook's own names with a content id made from them, and names that are only a GUID, as Teams writes them. It is a guess, so a forward carries them all the same.
- `Sight` looks at the cleaned page and says which pictures it shows and whether it shows anything. A file is either a picture shown there or listed; the reader, the list, replies and forwards go by that. A page that shows nothing gives way to the plain text.
- `Patience` is the one time limit for preparing an email. Every loop over a stranger's markup calls `Patience.Check()`. When the time is up the reader shows the words alone and says so.
- `Urls.Link` is what a click in the reader may open. `Urls.Written` is what a quoted or written link says; it also keeps `file:` and the addresses of other programs. Marks named `correspo-`, `data-source` and `data-signature` count only in text of our own (`own` in `MailHtml.Clean`).
- `CalendarReminders` handles events and follow-ups. `MailNotice` is the new-mail window.
- Test seams such as `Desk.Opening` and `ComposeView.Slow` exist only in builds with `CHECKS`. `Build.ps1` leaves them out, and `Smoke.ps1` proves it.
- `FileManager.ShowAsync` is the only way to show a file or folder outside Correspo. It looks for Foldera (its registry entry, or a running Foldera) and falls back to File Explorer. `FileManager.Above` says whether Foldera has administrator rights that Correspo lacks. Windows drops every message to it then, so nothing is asked of it. Nothing else may start `explorer.exe`.
- `FilePick` is the only way to choose a file (`Open`), a place to save (`Save`) or a folder (`Folder`). `QuickPick` opens Windows' dialog out of sight, asks Foldera through the message its own Ctrl+Alt+P sends, and presses Open once Foldera has written the name. If any step doesn't come about in time, the dialog is shown. Whether Quick Picker is on shows from whether that shortcut is taken; Foldera's settings are never read. For a place to save, `FolderBar` lies over the picker's last row, and `PickerView.Read` takes the folder from the picker's path bar and selection through UI Automation, off the drawing thread and only after the person has done something. The dialog behind it is never shown then; when the picker doesn't come, `Failed` sends the caller to Windows' own window.
- `Shades` colours the panes and `Ring` decides when a focus ring shows and what Ctrl+Z in a field may take back. `RecipientHistory` is the shared history of To, Cc and Bcc.
- `SubjectText.Filed` says what an email is to the subjects: mail, a notice about another email, a report, or nothing. Only the kind of an item (`ItemKinds`) makes it a meeting message, never its subject. A notice never merges two subjects.
- `Chains` decides which subject an email stands in. Emails that answer, pass on or name each other are a **thread**, which only ever grows. A subject is one or more threads of a title. Which ones is decided by the people, again whenever something arrives under that title, in the order in which the threads were begun and never in the order in which they came. So a mailbox gives the same subjects however it is read, and nothing waits. Two clients with one title stay apart. Drafts and notices are placed last and draw nothing.
- An index from before 1.4 keeps every subject it had: each becomes one thread, so nothing that stood together comes apart. Only titles that stood there several times are sorted once more.
- **One meaning of "found".** `SearchQuery` reads a search once. `SearchSql` asks the index with it, and `SearchWords` gives the same terms to the rows, the open email (`SearchWords.Pattern` for `Seek`) and the list of subjects. Words side by side are one term. `Stem` holds what Arabic writes onto the front of a word.
- The index table `own` holds what the sender wrote, only for emails that quote others (`message.quoted`: 1 those, 0 no quote, -1 not looked at yet and so counted as own). `MessageRow.Quoted` is the group of a row and `MessageList.Own` the size of the first. `MessageList.InOrder` is the one order. An index from before 1.3 is brought up to date by `Mailbox.DivideAsync`, from the texts that are there.
- `Accounts.Spoken` gives the unread or flagged state of the copy that stands for an email. Searches and list filters ask it; folder lists stay per copy.
- `IDirectory.PictureAsync` is where a mailbox supplies a sender's picture. `Faces.Show` in `Rows.cs` draws it, or initials, for rows, suggestions and the reader.
- `RecipientBox.ResolveAsync` counts everybody who fits a typed word, including people already on the line. One match resolves; more than one blocks Send.
- `FrameWindow.Mute` swallows Alt, F10 and Alt+Space in every window.
- `SafeFile` reads and writes the small files with somebody's choices (settings, calendar, accounts, registrations). A file that another program holds is `Locked` for this run and never written over. A damaged one is kept beside the new one as `.unreadable`. Whoever adds such a file uses it too.
- `Waits.LetGo` stands before every `WaitAsync(limit)`. The work goes on after the limit, and its error would otherwise be heard by nobody and end up in the problem record.
- `MailEditorView` brings a page that ended back with the text that was last read from it. Whoever keeps an editor open reads it about a second after a change, listens to `Returned`, and asks `BackAsync` before saving.
- `MainWindow.missed` holds the mail that came while the PC was locked or a screen saver ran. It is looked at every 30 seconds, only while there is something in it.
- `Quiet.ps1` starts the checks on a hidden desktop. Checks that need real screen pixels or the clipboard report "untested" there and run with `-Visible`.

## Design tokens

Everything a screen is built from lives in `UI.cs`, `Palette.cs`, `Icons.cs` and `App.xaml`. No other file names a font, a colour or a size of its own. The area "Foundations" checks all of it.

**Type** (`Type` in `UI.cs`). `Type.Text` is Segoe UI, as in Foldera. `Type.Display` (20 px and up) and `Type.Small` (12 px and down) are the same family and exist so a caller says what the text is for, `Type.Icons` for glyphs, `Type.Mono` for raw text. `Type.For(size)` picks the cut, and `LabelText` and `Symbol` call it for you. Sizes: `Type.Caption` 12, `Secondary` 13, `Body` 14, `Title` 16, `Subject` 20. Weights are Normal and SemiBold only. `Type.Set(window)` sets the family and 14 px and leaves smoothing and hinting at WPF's defaults (ClearType on the window). Never set `TextOptions` in the shell: the owner compared grey smoothing and Segoe UI Variable with Foldera's text on 22 December 2026 and found them rough. `FrameWindow` calls it, and menus and tool tips get the same from `Palette.Apply`. Fonts of message text, signatures and the editor are the user's and stay out of this.

**Space** (`Space` in `UI.cs`). The 4 px grid: `X1` 4, `X2` 8, `X3` 12, `X4` 16, `X5` 20, `X6` 24, `X8` 32.

**Sizes** (`Metric` in `UI.cs`). Roomy value, then the Compact one. The Compact preference picks, and `Desk.Restyle()` applies it to open windows. Read `Metric.X` in `Restyle()`, or use the resource where one is given.

| Token | Roomy | Compact | Resource |
|---|---|---|---|
| `TitleBar` | 48 | 42 | set by `FrameWindow` |
| `CommandBar`, `Command` (button height) | 48, 36 | 40, 32 | |
| `ButtonPad`, `ButtonGap` | 12, 4 | 9, 2 | `ButtonPadding`, `PrimaryPadding` |
| `SidebarRow` | 36 | 28 | |
| `SubjectRow` | 38 | 30 | |
| `MessageRow`, `RowPad` | 92, 12 | 52, 8 | `RowInset` (side margin of a row) |
| `Pane`, `PaneWide` | 16, 20 | 12, 16 | |
| `ReaderSide`, `ReaderTop`, `ReaderText` | 24, 20, 28 | 16, 14, 20 | |
| `IconButton`, `Glyph` | 32, 16 | 28, 16 | `IconButtonSize` |
| `MenuRow`, `Field` | 34, 34 | 26, 28 | menu style, `TextControlThemeMinHeight` |
| `IconLabel`, `Group` | 12, 16 | 8, 12 | `IconLabelGap` |

**Colour** (`Palette.cs`). Use the brush by its role:

| Brush | For |
|---|---|
| `AccentFill` | Anything filled: the primary button, the chosen segment, badges, ticked boxes, switches, sliders, today's disc. It is the accent exactly as picked. |
| `OnAccent` | Text and glyphs on `AccentFill`. Black or white, whichever reads. |
| `Accent` | Accent-coloured text and thin icons on a surface. Adjusted until it reads at 4.5 to 1. Never a fill. |
| `AccentMark` | Focus rings, the unread bar, grips and edges. `AccentFill` where that has 3 to 1 against the surfaces, otherwise `Accent`. |
| `Pick`, `Hover`, `Chosen` | Selected and hovered rows and buttons, and chosen names. Neutral: the page mixed with the text colour, never the accent. |
| `Ink`, `Sub` | Text and quiet text. |
| `Paper`, `Bar`, `Tabs`, `Canvas`, `Field`, `Line` | Surfaces and hairlines. |
| `PartHover`, `PartDown` | The veil on one part of a piece that is filled with the accent, such as the foot of Send. |
| `Stripes`, `StripesOver`, `StripesOn` | The ground of an invitation without an answer: a repeating gradient of two greys, made in `Palette.Stripes`. |

`Palette.Theme(resources)` points the theme's own check boxes, radio buttons, sliders and text boxes at the same brushes.

**Icons** (`Icons.cs`). `Icons.Clock`, `Search`, `Filter`, `Sort`, `SortUp`, `SortDown`, `Sun`, `Moon`, `Folder`, `FolderOpen`, `Flag`, `FlagFilled`, `Tick`, `Add`, `Close`, `More`, `Mail`, `ChevronDown`, `ChevronUp`, `ChevronLeft`, `ChevronRight`, `Back`, `Forward` are glyphs of the icon font. Add a glyph there, by what it shows, before using it. `MailIcons.NewMail()`, `Reply()`, `ReplyAll()` and `Forward()` are drawn. Never use a letter, a Unicode symbol or an emoji as an icon.

**Icon button.** `IconButton("Latest mail  Ctrl+L", Icons.Clock, action)` gives the 32 px square with a 16 px glyph, no outline, `Hover` under the pointer, `Pick` when pressed and a 2 px ring for the keyboard. The text before the two spaces is its name for screen readers, and all of it is the tool tip. Pass an element in place of the glyph for a drawn icon. `Chevron(name, open, change)` is the same button for opening and closing a part of the window. `Tool(hint, icon, action, caption)` stays the button with a label, and `Btn(..., "Primary")` the one filled button of a surface.

**Scroll bars.** Every `ScrollViewer` and `ScrollBar` takes the style in `App.xaml`: a 4 px thumb over the content, 7 px under the pointer, no track, no arrows. `Scrolling` in `UI.cs` shows a bar while its content scrolls or the pointer moves over it, and fades it one second later. Never give a scroll viewer a template of its own. A browser page can have nothing drawn over it, so its bar is the same control in a 14 px strip beside the page (`Edge` in `Correspo.Surface`), and all three panes look alike.

**Alt.** `FrameWindow` swallows Alt, F10 and Alt with any key, and refuses the window menu. Alt+F4, Alt with the number pad and Ctrl+Alt pass. The browser surfaces do the same in `Chords.Dead`. The one exception is Alt+Left and Alt+Right, which go back and forward as in every browser: `FrameWindow.Travel`, and `Chords.Travels` for a page. Give no other command a shortcut with Alt alone, and no label an access key.

## Style

Nullable and implicit usings are on. Prefer small files, file-scoped namespaces, records and primary constructors. Comment on why, not what. No speculative abstraction. A public type is public because another project uses it, otherwise it's internal. User-facing text uses British spelling, plain words and no exclamation marks.

## Checks

`tests/Correspo.Verify/Harness.cs` defines the runner. Each module owns `tests/Correspo.Verify/<Module>/*.cs` with one or more `IChecks` classes in namespace `Correspo.Verify`.

A check records one distinct, meaningful outcome with a readable id. It covers positive, negative, boundary and recovery behaviour. It asserts on real state such as stored bytes, delivered copies and database contents. Never weaken an expectation to match a bug.

Build and run one module on its own, with a private artifacts folder so parallel builds don't collide:

```powershell
$d=(Get-Location).Path   # the folder with Build.ps1
& "$d\.tools\dotnet\dotnet.exe" run --project "$d\tests\Correspo.Verify" -p:Only=Formats --artifacts-path "$d\.artifacts\Formats" -- --workspace "$d\TestData\Formats" --evidence "$d\evidence\modules\Formats"
```
