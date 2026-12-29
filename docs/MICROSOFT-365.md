# Correspo and Microsoft 365

Correspo has been in daily use with a real Microsoft 365 mailbox since December 2026. The automated checks run against a stand-in for Microsoft's service on the PC, so what the section "What only the real service can answer" lists stays open until somebody has seen it.

## In short

- Correspo talks straight to Microsoft's official interface, Microsoft Graph. There is no Correspo server in between, and no copy of the mail leaves the PC.
- You sign in on Microsoft's own page in your browser. Correspo never sees your password.
- Correspo can do only what you can do yourself in your own mailbox.
- Classic Outlook doesn't have to be open. The read-only Outlook connection stays as a second way in, and so does the practice mailbox.

## Set it up

An administrator does this once, in about five minutes.

1. Open [App registrations in Microsoft Entra](https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade) and choose **New registration**.
2. Name it **Correspo**. Keep "Accounts in this organizational directory only".
3. Under Redirect URI choose **Public client/native (mobile & desktop)** and enter `http://localhost`. Then choose **Register**.
4. The next page shows the **Application (client) ID** and the **Directory (tenant) ID**. Neither is secret. No client secret and no certificate are needed.
5. In Correspo: Preferences, Accounts, **Add account**, Microsoft 365. Paste both IDs and continue.
6. The browser opens. Sign in. An administrator sees the list of permissions and can approve it there. Ticking "Consent on behalf of your organization" approves it for everybody.

**Private addresses, such as Outlook.com and Hotmail,** can't use this registration: it lets in the people of your organisation only. They need a second one of the kind "Personal accounts only", which holds for every private address. `ACCOUNTS.md` has the steps. Correspo asks a private account for less: `Mail.Send.Shared` and `User.ReadBasic.All` below exist only for work and school accounts.

Use a registration of its own for Correspo, never the one of another program. Then either can be switched off without the other.

**Somebody who isn't an administrator** gets "Need admin approval" instead of step 6. An approval email reaches the administrator only if the organisation has switched on [admin consent requests](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/configure-admin-consent-workflow). Otherwise the administrator approves under Enterprise applications, Correspo, Permissions.

## What it asks for

All of them are *delegated*: they work only while you are signed in, and only for what you may do yourself.

| Permission | What it is for |
|---|---|
| `User.Read`, `offline_access` | Signing in and staying signed in. Your own name, title and number for the company signature |
| `Mail.ReadWrite` | Reading, read marks, flags, categories, moving, deleting, folders. The message being sent is a draft in your mailbox for a moment |
| `Mail.Send`, `Mail.Send.Shared` | Sending, also from a shared address you may send as |
| `Calendars.ReadWrite` | The calendar, invitations and answers to them |
| `MailboxSettings.ReadWrite` | Automatic replies and rules |
| `Contacts.ReadWrite` | Your contacts |
| `People.Read`, `User.ReadBasic.All` | Finding colleagues while you type a name, and their pictures |

**Why reading and writing together.** An administrator approves once instead of twice. Correspo's own rules carry the weight: nothing is sent, deleted or answered unless you do it.

## How sending works

1. Correspo saves the message as a draft in the mailbox, with a mark of its own, and writes down where.
2. It asks Microsoft to send **that draft**.
3. If the answer gets lost, Correspo looks for the message by its lasting id and by its mark. Still a draft: it wasn't sent, and sending again is safe. In Sent Items: it was sent. Nowhere yet: Correspo waits and asks again. It never sends a second time on a guess.

Bcc recipients are given to Microsoft separately and never stand in the message itself.

## Recalling a message

"Recall this message" is there for a sent message in a mailbox of a company or school.

1. Correspo asks Microsoft 365 to recall it. Microsoft offers this to other programs only as a preview, so it can be missing or change.
2. Where Microsoft doesn't take the request, Correspo says so and offers to open the message in Outlook on the web. There, choose the three dots above the message, **Advanced actions**, **Recall message**.

Either way Microsoft does the recalling, by its own rules. It reaches people in your own organisation, and others only if both organisations allow it. It also takes back copies that were already read, unless your administrator switched that off. The result comes as an email from Microsoft, usually within minutes, and Correspo can't show it earlier. A private Outlook.com address can't recall anything.

## Rules

Rules belong to the mailbox, and Exchange carries them out, also while this PC is off. Correspo reads them when you open Preferences, Rules. Another person sees the rules of their own mailbox. The sentence under each rule is put together on this PC from what the rule holds.

- **Everything Microsoft shows other programs of a rule** can be read and edited here: several words or people in one condition, all conditions, all actions, and exceptions.
- **How the parts go together.** All conditions have to fit. Several words in one condition are alternatives. A single exception is enough to stop the rule.
- **A part Correspo doesn't know**, because Microsoft added it later, is named in the sentence and in the editor, and stays in the rule when you change something else.
- **What can't be changed here:** a rule Microsoft marks as closed to other programs, and one Microsoft doesn't describe completely. The page says which it is.
- **"Run now" is Correspo's own work.** Microsoft offers no such request. Correspo looks for the messages in its copy of the folder, says how many fit, and changes exactly those after you agree. It never forwards, redirects or deletes for good by hand, and says what it leaves out. A rule that depends on something Correspo doesn't keep, such as internet headers, can't be run by hand.

## Sending later

Correspo gives the email its time in the property classic Outlook uses for "Delay delivery" and hands it to Microsoft, which sends it with this PC switched off. Preferences, Writing can leave that to Correspo instead. `SENDING.md` has the rules.

## Colleagues' calendars

"Add a colleague" under Calendars asks Microsoft when somebody in your organisation is busy. This needs no permission beyond those above. How much shows is up to that person and your administrator: usually only that a time is taken, and the title and place where they share more. Full calendars that somebody shared with you, with every detail, would need the further permission `Calendars.Read.Shared`, which Correspo doesn't ask for.

## Resending a message

"Resend this message" opens a sent message as a new draft with the same people, subject, text and files. Nothing goes out until you press Send, and the first message stays where it is.

## Meeting mail

Invitations, answers and cancellations are recognised by what Microsoft says they are, never by the words of the subject. Mail called "Declined: our offer" is ordinary mail. After the update Correspo asks once which of the emails it already knows are meeting mail, and corrects them.

## What changes on 31 December 2026

From that day Microsoft refuses programs that change certain details of a message already received or sent: subject, text, people and a program's own marks. Whether the request for a read receipt is one of them, its table doesn't say. Reading marks, flags and categories stay allowed. A new permission, `Mail-Advanced.ReadWrite`, would lift this. Correspo doesn't ask for it and works without it:

| What | From then on |
|---|---|
| Marking as read | Works as before |
| An email that asks for a read receipt | If Microsoft no longer lets Correspo take the request off, Correspo marks the email as read **on this PC only**, and it stays unread in Outlook and on the phone. That way Microsoft can't send a receipt by itself. If you say yes, Correspo sends the one receipt |
| Deleting such an unread email for good | Correspo refuses and says why, because Microsoft could tell the sender. Moving it to Deleted Items works |
| The reminder of a follow-up | Is kept on this PC. The flag and its due date go to Microsoft as before |

## What only the real service can answer

The stand-in behaves as Microsoft's documentation says. Where the documentation is silent, a real mailbox has to show it. Each is one small test with a harmless message to an address of your own.

| Question | If the answer is bad |
|---|---|
| Does the lasting id survive sending? | Correspo finds the message by its own mark instead |
| Does every recipient, and nobody else, see what they should, with Bcc hidden? | Sending stays off until it's right |
| Does marking an email as read send a receipt by itself? | Emails that ask for one stay unread until you answer |
| How long does Microsoft recognise a repeated invitation? | Correspo looks for the invitation before it repeats it. It does so already |
| Does changing only the reminder or "show as" of a meeting really tell nobody? | Correspo warns first |
| Is another address of the same person kept in From, or replaced by the main one? | Correspo compares before it sends, and refuses if it was replaced |
| How long does a sent message take to show up in Sent Items? | If it takes longer than expected, the message stays marked as uncertain. It is never sent twice on a guess |
| How fast is the first sync of a large mailbox? | Mail appears newest first, and the rest fills in |
| Does a shared address behave the same? | It's switched off for sending until it does |
| Does Microsoft take a recall from Correspo in this organisation? | Correspo opens the message in Outlook on the web instead |
| Which refusals really come after 31 December 2026, and in which words? | Any refusal of such a detail is treated in the same way, whatever its words |
| Where does an email wait that is to be sent later, and can Correspo take it back? | Correspo looks among the drafts and in the Outbox. If it can't take it back, it says so, and Preferences, Writing lets Correspo do the waiting |
| How much does a colleague's calendar show? | Busy times without titles |
| Does Microsoft say of every meeting message what it is? | Correspo looks at two other marks as well, and never at the subject |
| Does a changed condition replace the old one, or is it added to it? | Correspo reads what was kept, and if something old is left it names it once more. If that doesn't help, it says that the rule has to be looked at |
| Do other rules move when one gets a new place? | The list is read again after every change and shows what the mailbox holds |
| Does "my name isn't in To" also count a message that has me in Cc? | Microsoft's description leaves it open. It decides what Exchange does with new mail, and could make "Run now" count differently |
| Which rules does Microsoft close to other programs, and which does it not show at all? | A closed one is shown with the reason, and Edit is off. A rule that only one copy of Outlook carries out may be missing from the list |

## What Microsoft doesn't offer

| What | Instead |
|---|---|
| Recalling a message, as a finished function for other programs | It is a preview. See "Recalling a message" above |
| Running a rule on mail that is already there | Correspo does it itself. See "Rules" above |
| A flag for follow-up as an action, and "has no attachment" as a condition | They aren't offered for this mailbox. The practice mailbox has both |
| An announcement of new mail | That needs a server on the internet, which Correspo deliberately doesn't have. It asks about the Inbox every 30 seconds, and about the other folders and the calendar every 5 minutes |
| Leaving rules alone when their folder is deleted | Correspo switches off rules that file mail into a folder you delete, so no mail follows it. It doesn't delete them |
| Repeats on day 29, 30 or 31 of a month | Microsoft would move them to the last day of shorter months, so Correspo refuses and says so |

Subject folders and search live on this PC, as with every account. Drafts are in the mailbox too once you switch that on in Preferences, Writing: one begun here can then be finished in Outlook or on a phone, and the other way round.

## Privacy and safety

- The sign-in is encrypted by Windows for this Windows account. Removing the account in Correspo removes it, and the local copy of the mail if you want.
- Several real accounts are shown together from one folder. Outlook and the practice mailbox never mix with them.
- Addresses, texts and sign-in details appear in no log.
- An administrator can end the access at any moment, for everyone or one person: Enterprise applications, Correspo.

## Sources

Microsoft's public documentation, read on 24 December 2026.

- [Registering a desktop program](https://learn.microsoft.com/en-us/entra/identity-platform/scenario-desktop-app-configuration), [requests for approval](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/configure-admin-consent-workflow) and [answering them](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/review-admin-consent-requests)
- [Lasting ids and finding the sent copy](https://learn.microsoft.com/en-us/graph/outlook-immutable-id)
- [Complete messages (MIME)](https://learn.microsoft.com/en-us/graph/outlook-send-mime-message) and [sending a draft](https://learn.microsoft.com/en-us/graph/api/message-send?view=graph-rest-1.0)
- [Large attachments](https://learn.microsoft.com/en-us/graph/outlook-large-attachments) and [limits](https://learn.microsoft.com/en-us/graph/throttling-limits)
- [Asking for changes, folder by folder](https://learn.microsoft.com/en-us/graph/delta-query-messages)
- [Sending from a shared mailbox](https://learn.microsoft.com/en-us/graph/outlook-send-mail-from-other-user)
- [Permissions](https://learn.microsoft.com/en-us/graph/permissions-reference) and [who may approve them](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/configure-user-consent)
- [Invitations and Teams](https://learn.microsoft.com/en-us/graph/api/user-post-events?view=graph-rest-1.0)
- [Recall, preview only](https://learn.microsoft.com/en-us/graph/api/message-recall?view=graph-rest-beta) and [how recall works](https://learn.microsoft.com/en-us/exchange/mail-flow-best-practices/work-with-cloud-based-message-recall)
- Rules, read on 26 December 2026: [conditions](https://learn.microsoft.com/en-us/graph/api/resources/messagerulepredicates?view=graph-rest-1.0), [actions](https://learn.microsoft.com/en-us/graph/api/resources/messageruleactions?view=graph-rest-1.0), [size](https://learn.microsoft.com/en-us/graph/api/resources/sizerange?view=graph-rest-1.0) and [changing one](https://learn.microsoft.com/en-us/graph/api/messagerule-update?view=graph-rest-1.0)
- Sending later and colleagues' calendars, read on 26 December 2026: [the time an email leaves](https://learn.microsoft.com/en-us/openspecs/exchange_server_protocols/ms-oxomsg/718cf9a3-3276-4f77-9f65-2b8dcf536bad), [Microsoft's Exchange team on delayed delivery](https://techcommunity.microsoft.com/blog/exchange/so-how-does-this-deferred-delivery-thing-work/610174), [shared calendars](https://learn.microsoft.com/en-us/graph/outlook-get-shared-events-calendars)
- [The change of 31 December 2026](https://devblogs.microsoft.com/microsoft365dev/graph-api-updates-to-sensitive-email-properties/)
