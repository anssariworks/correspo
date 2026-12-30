# Correspo privacy policy

29 December 2026

Correspo is a mail program for Windows, published by Hassan Al Anssari. The Microsoft Store shows the publisher as Anssari. In this policy, "we" means the publisher and "you" means the person who uses Correspo.

## In short

- Your mail travels between your PC and your mail service, and nowhere else.
- We have no server, and you have no account with us. We can't see your mail, your address or your password.
- Correspo contains no advertising, and sends no usage figures and no error reports.

## What Correspo works with

To do its work, Correspo reads and changes these things in the mailbox you add, and only there:

- your name and email address, to show whose mailbox it is and to write From;
- your emails, their files and folders, to show, search, sort, write, send, move and delete them;
- with Microsoft 365 and Outlook.com also your calendar, contacts, automatic replies and mail rules, and at work the colleagues you look up and, for those you add to your calendar, the times when they are busy.

Correspo sends, moves or deletes something only when you do so, or when you have set it to happen. A read receipt goes out only if you agree or have chosen "always". The mailbox of classic Outlook is only read, never changed.

## What is kept on your PC

Correspo keeps its data in the folder `%LOCALAPPDATA%\Correspo` of your Windows account:

- a copy of your mail's addresses, subjects and text, and of the pictures in the text of newer emails, so that lists, search and opening are fast;
- drafts with their files, and mail that waits to be sent. If you wish, drafts are also kept in your mailbox: see "Drafts";
- for emails you deleted, the folder each one was in, so that it can be brought back. Subjects and text aren't in that list;
- your settings, signatures and the people you have written to;
- words you often use, if suggestions are switched on: see "Suggestions while you write";
- files you opened from an email, so that they open at once the next time. The working copies that other programs open are deleted when Correspo starts again;
- pictures from the internet that emails showed, for up to 60 days;
- a small list of errors, and one of how long opening took, both without mail or addresses. Nobody receives them unless you send them yourself.

Preferences, Storage shows how much the copies of emails, files and pictures take. You can clear them there at any time, and choose how large and how old they may get. The list of your mail and its search stay until you remove the account.

A copy that was installed with the setup program also keeps a technical record of its updates in `%LOCALAPPDATA%\velopack`, without mail or addresses.

A copy from the Microsoft Store keeps what it writes in a folder of its own, which Windows makes for it under `%LOCALAPPDATA%\Packages`. If another copy of Correspo has been used on the PC before, it goes on with that one's data, in that one's folder, and uninstalling it leaves that folder as it is.

The copy of your mail is protected by your Windows account, but Correspo doesn't encrypt it. If the PC is lost, Windows' own device encryption protects it, provided that it is switched on.

Two features use what Windows keeps. The Attach menu reads the lists that Windows keeps of the files you opened last, also in Office, and Correspo doesn't store them. If you choose Correspo as your default mail app, it enters itself in Windows' list of mail apps. Uninstalling takes it off again.

## Your settings in one file

This is off until you switch it on in Preferences, Accounts. From then on Correspo keeps one more file, in the folder `Correspo` in your documents. If the PC is replaced or set up again, that file brings back what you had. In it are your settings, your signatures with their pictures, your choices for the calendar with the colleagues you added to it, and your accounts with their addresses and servers. Your passwords, your keys and your mail are not in it.

The file isn't encrypted, because you may need to open it on another PC. If OneDrive or another program copies your documents to the internet, it copies this file as well. When you switch it off, Correspo no longer writes the file, and the one that is there stays until you delete it. Up to version 1.3.0 the file was written from the start. The first start of a later version switches that off, and you can switch it on again.

## Finding the email of a saved file

This is off until you switch it on in Preferences, Reading. From then on Correspo keeps a list on your PC of the files you save from emails: the file's place, its size, a fingerprint of its contents, and the email it came with. It also puts "Show its email" into the menu you get when you right-click a file.

Windows marks every file from the internet as such. Into that mark Correspo writes one more line, a random code without any meaning. The contents of the file stay exactly as they were. Switching it off deletes the list and takes the entry out of the menu.

## Signing in

**Microsoft 365 and Outlook.com:** you sign in on Microsoft's own page, in your own browser. Correspo never sees that password. It receives a key for your mailbox, which Windows encrypts for your Windows account.

**Gmail, Yahoo, iCloud, Proton Mail and every other mail service:** Correspo keeps the password you enter, encrypted by Windows in the same way. With most of them it is an app password, which the service makes for Correspo alone. The password goes only to your mail service. With Proton Mail it goes only to Proton Mail Bridge, Proton's own program on your PC.

## What your mail is never used for

Correspo uses your mail only for what you see and do in it: reading, searching, writing, sending and organising.

- Your mail stays on your PC and with your mail service. We don't receive it, so we can't sell it or pass it on.
- It isn't used for advertising, or to judge whether somebody may have a loan.
- No person reads it but you.
- It isn't used to develop, improve or train general artificial intelligence models.

## Drafts

What you write is saved on your PC. In Preferences, Writing you can switch on that it is also saved in the Drafts folder of your own mailbox, so that you can go on with it on another device. Unfinished emails, with their files and recipients, then reach your mail service before you send them. This is off until you switch it on. In versions 1.1.0 and 1.2.0 it was on from the start; drafts that went to your mailbox then are still there.

## When Correspo reaches somebody else

**Pictures in emails.** Many emails hold pictures that lie on the sender's server. Correspo loads them by itself, except in Junk Email. The sender's server then learns that the picture was loaded, when, and from which internet address, which shows roughly where you are. Correspo sends no cookies and no name with it. Correspo keeps the picture for a while, so the server isn't asked again each time you open an email that shows it. You can switch this off in Preferences, Reading. Then Correspo asks for each email.

**Links and files.** A link you click opens in your browser, and a file you open goes to the program Windows uses for it. Their own rules apply from there.

**Synonyms.** The words in the menu come from a list inside Correspo, and nothing is asked online. If you choose "More synonyms…", your browser opens that one word at [Merriam-Webster](https://www.merriam-webster.com/thesaurus). Its own rules apply there.

**Unsubscribe.** The button appears only on mailing lists that offer it, and Correspo does nothing before you confirm. Then it tells the address the list has named that you want no more of these emails. That server sees your internet address and which subscription it is about. Some lists take it on their own page or by email instead. Then your browser opens that page, or an email is prepared that you send yourself.

**Updates.** A copy that was installed with the setup program asks GitHub at its start and once a day whether there is a newer version, and downloads it if there is one. GitHub sees your internet address, as every website does, and nothing about you or your mail. You can switch this off in Preferences, About. GitHub's rules are in its [privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement). A copy from the Microsoft Store never asks GitHub. The Store updates it.

**Windows.** Emails are drawn by Microsoft Edge WebView2, a part of Windows. What Windows and its parts report to Microsoft is up to your Windows settings and Microsoft's [privacy statement](https://www.microsoft.com/en-us/privacy/privacystatement).

## Suggestions while you write

Correspo can suggest how a sentence goes on. It learns this on your PC from the emails you have sent. No online service takes part, and what it has learned never leaves the PC.

It keeps, unencrypted in the folder named above: single words from your sent emails, names among them; how often one word follows others; which emails it has read, as numbers without their content; and which suggestions you took. It doesn't keep whole emails, and it leaves out addresses, links, everything with digits, and lines that speak of passwords or codes. It can't recognise a password that stands alone and looks like a word.

Preferences, Writing has a switch, and a button that deletes everything learned. The switch stops the learning and keeps what is there. Deleting a sent email doesn't remove its words; the button does.

## Deleting everything

1. **One mailbox:** Preferences, Accounts, "Remove from this PC". This deletes its key, the copy of its mail, its drafts and the words learned from it on this PC. The mailbox itself stays as it is, with the drafts that are in it.
2. **Everything:** close Correspo and delete the folder `%LOCALAPPDATA%\Correspo`, and the folder `Correspo` in your documents if there is one. Uninstalling Correspo doesn't delete them, so that your drafts aren't lost by accident. With a copy from the Microsoft Store it is different: Windows deletes what that copy wrote when you uninstall it, with unsent mail and any drafts that exist only on this PC.
3. **The permission:** you can also withdraw it at the mail service. An app password is deleted where you made it. For Google that is [App passwords](https://myaccount.google.com/apppasswords). For Outlook.com, take Correspo off the list of apps in your Microsoft account. For Microsoft 365 at work, ask your administrator.

We hold nothing about you, so there is nothing we could delete. If you write to us, we use your message only to answer you, and delete it if you ask.

## Children

Correspo isn't made for children. We collect no data from anybody, and so none from children.

## Changes

If Correspo starts to handle data differently, this page changes first, with a new date at the top. If the change concerns data you have already given Correspo access to, Correspo asks you before it takes effect.

## Contact

Hassan Al Anssari, official.anssari@gmail.com, Dubai, United Arab Emirates
