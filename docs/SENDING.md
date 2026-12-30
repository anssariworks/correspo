# Safety review of sending

Done on 23 and 24 December 2026, before version 0.5.0. A reviewer who had not written the code read every step from Send to the mailbox and looked for ways to send the wrong thing, to the wrong person, twice, or not at all. Each finding was then checked in the code. Those that held are fixed. All but the last in the table have a check of their own in the area "Sending safely". No message left this PC.

## Found and fixed

| What could happen | Now |
|---|---|
| A half-typed name was completed by Send, and nobody saw to whom | Send stops once and shows the name with its address. Sending again accepts it |
| "Try again", pressed while the draft was still opening, could send it twice | It waits for the draft, and one message goes |
| An invitation whose answer got lost could go out a second time | It keeps one identity. Repeating it invites nobody twice, and the window says so |
| A reply could go to another organisation than the sender's, because the email asked for it | A line in the draft shows both addresses |
| A sender could use somebody else's address as a display name | The real address is shown in place of that name |
| Bcc recipients inside a saved email that is attached were passed on | They are removed from the attached copy, however deeply one email lies in another. Since 1.4.0 also inside Outlook's own `.msg` files and inside zip files. A file that is encrypted or damaged can't be read, and goes as it is |
| A cloud file with an unusable link left the message without a word | Send refuses and names the file |
| A note such as "Add at least one recipient" could vanish at once if Send was pressed right after typing | It stays until something changes |
| A draft with a save conflict was sent in one of its two versions | Send stops and says where the other version is |
| Two Windows sessions could use the same drafts and waiting mail | The second one is told that Correspo is already open |
| Changing the mailbox while a draft was being made could move it to the other mailbox | It stays with the mailbox it was asked in |
| Correspo was closing after a waiting message, and that message was thrown away meanwhile. Now and then closing then stopped without a word | Closing goes on, and asks about any other message that still waits |

## Checked and sound

Double clicks on Send, cancelling and discarding at the last moment, a killed program, the last words typed, changed or deleted attachment files, Bcc in replies and quotes, line breaks smuggled into addresses, local paths in the message, a From address that isn't yours, and the wall between practice and real mail. The read-only mailbox refuses to send at three separate places.

## Real mail services, version 0.6.0

Since 0.6.0 Correspo can send through Microsoft 365, Gmail and other mail servers. Every rule below is checked against stand-ins that run inside the test and lose answers on purpose. No test sends a real message.

**When the connection breaks in the middle of sending,** Correspo first finds out what happened and never sends again on a guess.

| What broke | What Correspo does |
|---|---|
| The message never reached the service | It waits until that is certain, then sends it. With Microsoft 365 this takes about two minutes |
| It left, but the answer got lost | It finds the message in the mailbox and counts it as sent |
| Nobody can tell | The message stays marked as uncertain, and you decide |

**Microsoft 365.** The message is first stored as a draft in the mailbox. Its recipients are read back and compared, and only then is it sent. Bcc recipients never appear in the text of the message.

**Gmail and other mail servers.** A message goes to all of its recipients or to none: the first refused address stops it for everybody. Gmail files the sent copy itself. On other servers Correspo stores exactly one copy in Sent, even if the PC loses power in between.

**The few seconds of "Undo" after Send** work everywhere, because the message is still on this PC. For a time of your choice see "Schedule send" below.

## Several accounts together, version 0.7.0

All real accounts share one set of drafts and one Outbox, so nothing can go out twice through two of them. Each message keeps its account from the first word to the sent copy, and goes only through that account's own service.

When the second account is added, messages that were waiting there might already be on their way. They don't go on by themselves: each stops and asks you to look in Sent Items first. Messages of the account whose files became the common ones go on waiting as before.

An invitation is shown in the calendar as soon as you press Send. If the service refuses it, the change goes back, the reason is shown, and the window comes back with everything in it.

## Schedule send, version 0.9.0

An email can wait for a time you choose. Who sends it then depends on the mailbox:

| Mailbox | Who sends it | Has the PC to be on? |
|---|---|---|
| Microsoft 365 | Microsoft. Correspo hands the finished email over with its time | No |
| Microsoft 365, with "Correspo" chosen under "Who sends an email you scheduled" in Preferences, Writing | Correspo | Yes, with Correspo open. If it was closed at that time, the email goes out at the next start |
| Gmail and other mail accounts | Correspo | Yes, as above |

Until its time the email can be sent at once, given another time, or cancelled and edited. A handed-over email is taken back from Microsoft first, and only then can the draft be changed. If Correspo can't tell whether that worked, it says so and doesn't send a second one.

Microsoft documents how a program sets the time. It doesn't document in which folder the email waits, or whether a program may always take it back. Correspo looks in both possible places. The checks cover both, with lost answers and closed programs, against a stand-in. **A real mailbox hasn't shown it yet:** the first scheduled email should go to your own address.

What only a real mailbox can show is listed in `MICROSOFT-365.md` and `ACCOUNTS.md`. The first real messages should go to your own addresses only.
