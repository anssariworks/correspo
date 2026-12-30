# The manual

What Correspo does in detail, how to build it and how to check it. The short version is in the [README](../README.md).

## Run

Install Correspo with its setup program, or unzip the portable copy anywhere and open `Correspo.exe`. A build of your own is in `dist\Correspo-win-x64` or `dist\Correspo-win-arm64`. No administrator rights are needed. The only thing Windows must already have is the Microsoft Edge WebView2 Runtime, which is part of Windows 11.

The first start shows a short introduction and then asks where your mail is:

- **Practice mailbox.** A fictional mail service on this PC with invented people and four months of correspondence. Everything works there, including sending, recall and meetings, and nothing can leave the computer. It stays available whatever else you add.
- **Microsoft 365, Outlook.com, Gmail, Yahoo, iCloud, Proton Mail or another mail account.** Real mail, reading and sending. [ACCOUNTS.md](ACCOUNTS.md) says what each service wants. Microsoft 365 needs an administrator once: [MICROSOFT-365.md](MICROSOFT-365.md).
- **Outlook, read-only.** Shows the mailbox of classic Outlook while that is open. This connection has no code that sends, saves, moves or marks anything.

Preferences, Accounts changes the choice at any time and shows the introduction again.

| Start option | Effect |
|---|---|
| `--profile <folder>` | Keeps all data in that folder. Use it to try something without touching your normal profile. |
| `--company-signature <file>` | Adds a company signature: [COMPANY-SIGNATURES.md](COMPANY-SIGNATURES.md). |
| `mailto:...` | Starts a new message. |
| `<file>.eml` | Opens a saved message. |

Data lives in `%LOCALAPPDATA%\Correspo`. Closing Correspo and deleting that folder resets everything. If you keep a settings file in your documents, it stays: see "Settings in one file".

## Good to know

- **Pictures from the internet** load by themselves, except in Junk Email, where Correspo asks first. Preferences, Reading has the switch; with it off, Correspo asks for each email unless you trust the sender. Correspo fetches the pictures itself, without cookies or your identity, but a sender can still see that a picture was loaded.
- **Read receipts** are sent only when you agree. Preferences, Reading offers three choices: ask each time (the default), always and never.
- **Saved messages** (`.eml`) open from the More menu, or by dropping them on the window. Outlook's own `.msg` files open in the program Windows uses for them.
- **Signatures** have a default for each account. Changing From changes the signature with it, unless you picked or edited it yourself.
- **Several accounts.** From the second one on, real accounts are shown together. The strip at the left shows all of them or one, and the first button of the tool bar hides it. The practice mailbox has two accounts to try this with.
- **Find in an email:** Ctrl+F. Enter goes on, Shift+Enter goes back. Forward is Ctrl+Shift+F, and Ctrl+Shift+E searches the list on screen.
- **Storage.** Preferences, Storage shows how much room the copies of your mail take on this PC, clears them with one click, and sets how large and how old they may get by themselves. Mail, drafts, calendar and settings are never cleared.
- **Leftover pictures.** When somebody deletes a part of an email, Outlook often leaves its pictures behind. Correspo doesn't list them as files. The menu of the email shows them: "Show 3 pictures the text doesn't use". A forward takes them along.
- **Drafts** are saved on this PC as you write. "Saved" with the time, at the end of the subject line, means that it is on the disk. One from your phone or from Outlook opens for writing with a click.
- **Drafts in the mailbox too.** Preferences, Writing has a switch for this, and it is off until you want it. With it on, a draft goes to the mailbox's own Drafts folder ten seconds after you stop, or at once when you close it, and there is one copy of it. If a draft was really changed in both places, the one on this PC goes on, the other one goes to Deleted Items, and Correspo says so. If a mail server can't take drafts, they stay on this PC, and a note says so.
- **Corrections.** Correspo begins sentences with a capital letter and puts common typing mistakes right. Ctrl+Z straight afterwards brings your own word back, and it then stays. A red line marks a word that is probably wrong. Click it, with either button, and choose the right one. A blue line marks a slip of grammar, and a right-click shows what it probably should be. Preferences, Writing has a switch for each.
- **Synonyms** are in the menu of a right-clicked word. "More synonyms…" opens that word at Merriam-Webster in your browser.
- **Lists.** The arrows beside the two list buttons offer other bullets and numbers. A right-click in a numbered list restarts it, goes on from the list before it, or sets the number it begins with.
- **Mentions.** Type @ and a name, and choose the person. They are added to To.
- **Tabs.** Ctrl+click opens an email in a tab of its own, and so does "Open in new tab" in its menu. Ctrl+Shift+click picks several emails. The middle mouse button opens a tab as well, and on a tab it closes it. Ctrl+W closes the tab in front. Hold a file or an email over a tab and it opens after a moment; on the tab of a draft you can also let go.
- **Attach** offers the files you used last, opened or saved, also those that Office opens from OneDrive. A program that doesn't tell Windows what it opens isn't in there.
- **Fonts.** The lists hold the common Microsoft fonts that your PC has. Aptos often isn't among them, because Office keeps it to itself. Preferences, Writing then has a link to Microsoft's free download. A text in a font your PC lacks keeps its name, and the font box says that another one is shown.
- **Back to the top.** Once you have scrolled down a long email, an arrow at its lower right leads back up.
- **From a search into the email.** An email that you open from a search shows the words you searched for, with their count and arrows. Up and Down go from one to the next, and Esc closes it.
- **Suggestions.** Grey words after the caret show how you usually go on. Tab takes them. They are learned on this PC from your sent mail; Preferences, Writing has the switch and "Forget what was learned".
- **Recall and resend** are in the menu of a sent message. In a Microsoft 365 mailbox Microsoft does the recalling, by its rules: [MICROSOFT-365.md](MICROSOFT-365.md).
- **Meetings** can carry files, be saved as drafts, and show in the calendar as soon as you send them. Dragging over a time in the calendar opens a menu with "New event", "New all-day event" and "New online meeting"; a double-click starts an event at once. A meeting that you drag to another time opens with that time filled in, and nobody hears of it before you send. An event of your own moves at once, with Undo. If you only add or remove people, Correspo asks whether everybody gets the update or only they do. Drag the edges of the shaded time in the availability box to make the meeting longer or shorter.
- **Rules** are a page in Preferences. They belong to the mailbox, so in Microsoft 365 they also work while Correspo is closed. The + beside "Mail folders" makes a folder.
- **Sending** waits a few seconds, so you can cancel. Closing Correspo while a message is still waiting asks first.
- **When nobody can tell whether an email was sent.** The connection can break at the very last moment, and some mail services then can't say what became of the email. Correspo looks for ten minutes, and never sends it a second time by itself. After that you decide: "It arrived", or "Make it a draft again".
- **Schedule send** is behind the arrow at the foot of Send. In a Microsoft 365 mailbox Microsoft sends the email at its time, even with this PC switched off. With other accounts Correspo does it, so it has to be open then. The waiting email is in Drafts; right-click it to send it now, change the time, or cancel and edit.
- **Enter** goes to the next line, and twice leaves an empty one, as in Outlook. Preferences, Writing can leave a small space after every Enter instead.
- **Colleagues' calendars.** "Add a colleague" under Calendars opens that person's calendar beside yours, with the same hours next to each other. Closing it, or clearing its tick, gives yours the whole width again. An empty place in it starts a meeting with that person.
- **Folders** can be created, renamed and deleted, and Undo brings a deleted folder back. Emptying Deleted Items or Junk is permanent and asks first.
- **Subjects** are for correspondence. Invitations, answers to them and cancellations make no subject, and neither does mail without a title. Correspo goes by what an email is, not by its words. Automatic replies, receipts and delivery reports sit with the email they are about.
- **Two searches.** The field in the title bar searches all mail. "Search" above the messages narrows the list you are looking at; type `from:` for people, or use its filter button.
- **What a search finds.** Words are looked for as you type them, side by side, and the last one may be unfinished. `from:dana cover` asks for a person and a word, `OR` takes either, and a minus leaves out: `cover -draft`. Emails that say it themselves come first, then those that only quote it. Dates are read as Windows writes them, and by name: `received:monday`, `received:march`, `before:2025`.
- **Dark emails.** In a dark theme emails are shown dark as well, with their pictures unchanged. "Show original colours" in the reader's More menu shows one email in its own colours, and Preferences, Reading turns this off for good. Printing, saving, replying and forwarding always use the original colours.
- **Showing a file in its folder** opens Foldera when it is on this PC, and File Explorer when it isn't. If Foldera runs as administrator, Windows keeps Correspo away from it. Correspo then says so and uses Windows' own windows. Close Foldera and open it normally to put that right.
- **Files of earlier emails.** When an answer quotes older emails, their files stand under each quoted Subject line. Double-click to open one, drag it to a folder or another program, or press its arrow for the menu. They come from the original email in your mailbox; if that email isn't there, nothing is shown.
- **Company signatures** are one file from your company. Your details come from its directory, the address in From decides which one is used, and shared addresses never show a person. "Best wishes," stands above it. Both can be changed in Preferences, Signatures, and a double click opens the signature in one message: [COMPANY-SIGNATURES.md](COMPANY-SIGNATURES.md).
- **Subjects with the same name** but different people stand under one row. Its arrow opens it.
- **If something goes wrong,** Preferences, About, "Copy details for a problem report" gathers versions and errors, without mail, names or addresses.
- **Your Outlook signature** is never copied by itself. If you want it as a backup: Preferences, Signatures, "Import…" opens in Outlook's own signature folder.
- **The Attach menu** lists the six files you had open last, then "Choose files…" for any other file.
- **Compress** is in the arrow menu of a file you have attached. It makes photos, Word, PowerPoint, Excel and PDF files smaller by giving their pictures a sensible size. Your own file stays as it is, and only the copy in the email changes. Signed and protected PDFs are left alone. So is a file that would hardly get smaller. "Rename…" is in the same menu.
- **Date and sender in file names.** While you save, two buttons beside the name add the date and the sender of the email. Preferences, Reading, "Files you save" sets how the date is written; at first it is 20261228.
- **From a file to its email** [Experimental]. Switch on "Find the email a saved file came with" in Preferences, Reading. From then on a right-click on a file you saved offers "Show its email". It also works after the file was renamed, moved or edited. Files saved before the switch are not known.
- **Unsubscribe** stands above an email from a mailing list that offers it. Correspo asks before it does anything.
- **Known name, new address.** Correspo says so when somebody you know seems to write from an address you have never seen, or from one that nearly looks like a known one. Preferences, Reading has the switch.
- **Attaching and saving** open Foldera's Quick Picker when Foldera is running and its Quick Picker is switched on (in Foldera's own settings). To attach, choose a file and press "Use file". To save, go to a folder or select one; the bottom row shows the file name and that folder, and Save puts it there. Otherwise Windows' own window opens.
- **Undo.** While you write, Ctrl+Z takes back what you wrote, in the text, To, Cc, Bcc and the subject, and nothing else. In the list and while you read, it takes back what you last did to an email.
- **Keys while you write.** Ctrl+B, Ctrl+I and Ctrl+U make text bold, italic and underlined. Ctrl+Shift+V pastes the words alone, without their colours and sizes. The keys for emails, such as Ctrl+Shift+V for Move, work in the list and while you read.
- **Subjects** can be sorted by latest mail, by activity (most messages first) or from A to Z. Click the button beside "Subjects", or right-click it to choose.
- **Writing.** Send, the addresses, the subject, the text tools and the page are one surface. Tools that don't fit a narrow window move into More.
- **Back and forward.** Alt+Left goes back to where you were and Alt+Right forward again, as in a browser. The mouse's own back and forward buttons do the same. Preferences, Appearance can put two buttons for it at the top of the window.
- **The Alt key by itself does nothing** in Correspo. Alt+F4, Alt+Tab and AltGr letters still work, because those belong to Windows and to the keyboard.
- **The open email in the list** has an outline or is filled with the accent colour: Preferences, Appearance.
- **The time of day** is written in 24 or 12 hours everywhere in Correspo: Preferences, Appearance. What you type is understood either way.
- **Today, Yesterday, Older.** The word stands above the first email of each part, in every list.
- **Bring back.** A right-click on an email in Deleted Items puts it back where it was. Ctrl+Z in the list does the same straight after deleting, also for a draft.
- **Paste as attachment.** A right-click in a draft offers it while a picture or a file is copied.
- **What you just saved.** After you save a file, a card in the lower right corner offers "Open" and "Show in folder". It goes by itself after ten seconds, and stays while you point at it. Several stand above one another with the newest at the bottom. F6 takes the keyboard to it.
- **Files you open from an email** can be edited. Word and Excel ask once with "Enable Editing", because the file came by email. What you save there is a copy on this PC and not in the email; Correspo keeps it for 30 days. Use "Save as" to keep it for good.
- **All files of an email are in sight**, however many there are. When there are very many, each becomes smaller and a long name is shortened in the middle. Point at it for the whole name.
- **Online archive.** In classic Outlook it belongs to the account it is from. Its emails are in the lists and its folders under "Mail folders", but it is no account of its own.
- **New mail** shows in the corner while you work in another program, with the first words of its text and a flag to press. What arrived while the PC slept is announced in one line. The bell on it keeps Correspo quiet for an hour or until tomorrow. Preferences, Notifications sets whose mail is announced, from which accounts, with or without a sound, and the hours, days and meetings in which it isn't. A small red circle on the taskbar button says that there is unread mail.
- **Sender circles** show a picture when the mailbox supplies one, and initials otherwise. The read-only Outlook connection supplies none yet.
- **Updates.** A copy that was installed with the setup program looks for a newer version at its start and once a day, fetches it, and installs it at the next start: Preferences, About has the switch. The Microsoft Store updates its own copies, and a portable copy is replaced by hand.
- **What's new.** After an update an email from Correspo opens once with the changes. It isn't in your mailbox and is gone when you leave it. Preferences, About shows it again.
- **Default mail app.** Preferences, Accounts puts Correspo on Windows' list of mail apps and opens the page of Windows where you choose it.
- **Settings in one file.** This is for a new PC, or for the day this one is set up again. Switch it on in Preferences, Accounts. From then on Correspo keeps `Correspo settings (name of the PC).json` in the folder `Correspo` in your documents up to date. It holds settings, signatures and accounts, without passwords and without mail. On the new PC, put it into the same folder before the first start, and Correspo offers to bring everything back. Preferences, Accounts can also read it later.
- **Automatic replies** are a page in Preferences. Type in "Search settings" (F3) to find any setting.

## Build

```powershell
.\Build.ps1                      # ARM64 and x64
.\Build.ps1 -Architecture arm64  # one of them
.\Build.ps1 -Zip                 # also makes archives with their SHA-256
.\Build.ps1 -Wait                # if Correspo is open, the new version takes its place once you close it
.\Build.ps1 -Installer           # also makes the setup program and the update files: RELEASING.md
```

Every build writes over the files in the one folder and never takes `Correspo.exe` away. So you can pin it to the taskbar once, and the pin stays through all later builds.

The scripts use the .NET SDK in `.tools\dotnet`, or an installed .NET 10 SDK when that folder is missing. `.tools` isn't part of the source on GitHub.

## Check

```powershell
.\Verify.ps1                     # everything
.\Verify.ps1 -Area "Core loop"   # one area
.\Smoke.ps1                      # the finished package, on clean profiles
.\SmokeStore.ps1                 # the package for the Store: installs it, tries it and removes it. Needs Developer Mode in Windows
.\SmokeUpdate.ps1                # installing, updating and removing, with a test version under another name
.\SmokeFoldera.ps1               # opening, choosing and saving with the real Foldera, if it is on this PC
```

`Verify.ps1` builds once, runs the areas on disposable profiles and measures speed alone at the end. It leaves you the PC: low priority, half of the processor, and never more than two areas at once. The second only starts while there is memory to spare. `-Lanes 4` makes it faster when nobody is working there. It fails when a check fails, when an area hangs, when an area doesn't run, and when an area runs fewer checks than it should.

The checks open real windows, but on a hidden desktop of their own, so nothing appears on your screen and you can keep working. A handful of checks need the real screen or the Windows clipboard and report "untested" there. Run those for a few seconds with the windows visible:

```powershell
.\Verify.ps1 -Visible -Area "Reader on screen","Editor surface","Dragging by hand","Frames on screen"
```

`Smoke.ps1` works the same way and takes `-Visible` too.

Run the checks with ordinary rights. In a program that runs as administrator, Windows starts the part that draws emails outside the hidden desktop, and the checks stop with "The message display could not start". Either open PowerShell normally or add `-Visible`.

Results are in `evidence\RESULTS.md`, `evidence\suite.txt` and `evidence\screens`.

## See what is slow

Correspo writes how long the start and each opened email took to `%LOCALAPPDATA%\Correspo\timings.log`: milliseconds, sizes and where the text came from, and no word of any mail. `asked text … sign-in … answer … rest` tells whether the time went to the queue, the sign-in, Microsoft or the line.

If Correspo ever closes by itself, the next start writes down in `problems.log`, in the same folder, which of its own functions were running at that moment. It holds no word of any mail either.

## Go back to an earlier version

Each build updates the one app folder under `dist` in place. The package of the version before it is kept as a zip under `dist\previous`: close Correspo, unzip it anywhere and start its `Correspo.exe`. Settings and drafts are shared between versions. If an older version can't read a newer local index, it rebuilds the index from the mailbox.

## More

- [ARCHITECTURE.md](ARCHITECTURE.md): modules and the rules that hold everywhere.
- [SENDING.md](SENDING.md): the safety review of sending.
- [ACCOUNTS.md](ACCOUNTS.md): signing in to each kind of mailbox, and what differs between them.
- [MICROSOFT-365.md](MICROSOFT-365.md): registering Correspo with Microsoft, its permissions, and what a real mailbox still has to show.
- [COMPANY-SIGNATURES.md](COMPANY-SIGNATURES.md): the file, the promises and the checks before clients see one.
- [PRIVACY.md](PRIVACY.md): the privacy policy. `site` holds the same text and a home page for a website.
- [RELEASING.md](RELEASING.md): the installer and the updates. `BuildStore.ps1` makes the package for the Microsoft Store.
- [THIRD-PARTY-NOTICES.txt](../THIRD-PARTY-NOTICES.txt): licences of the libraries it contains.
