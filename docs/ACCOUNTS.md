# Accounts

Preferences, Accounts is the place for everything here. The same choices are in the introduction and in the menu at the right end of the status bar.

| Mailbox | How you sign in | What Correspo can do |
|---|---|---|
| **Practice mailbox** | Not at all. It's invented and stays on this PC | Everything, also sending. Nothing can leave the computer |
| **Microsoft 365** | On Microsoft's page, once an administrator has registered Correspo: `MICROSOFT-365.md` | Mail, sending, calendar, people, rules, automatic replies |
| **Outlook.com, Hotmail** | On Microsoft's page, once somebody has made a registration for private accounts: see below | Mail, sending, calendar, contacts, rules, automatic replies |
| **Gmail, Yahoo, iCloud, AOL, Fastmail** and others | With an app password, which the service makes for Correspo alone | Mail and sending |
| **Proton Mail** | With a password from Proton Mail Bridge, Proton's own program on the PC | Mail and sending |
| **Another mail account** | With its password and its server names | Mail and sending |
| **Outlook, read-only** | Not at all. Classic Outlook has to be open | Reading only |

**With two or more real accounts,** Correspo shows them together. A strip at the left has "All" and one square for each account, and the button at the left end of the tool bar hides or shows it. With one account there is no strip. New mail is fetched and announced for all of them.

- **All** shows the mail of every account in one list, and subjects span the accounts. A square shows one account by itself.
- **A new message** goes from the account you are looking at. An answer goes from the account that received the email.
- **What an account can't do** is greyed out for its mail only. Rules and automatic replies belong to one account each, and the page asks which.
- **When the second account comes,** the mail of the first is moved into the common folder, not fetched again. A message of the other account that was waiting to be sent stops and asks you to look in Sent Items first.

The practice mailbox and read-only Outlook never mix with real accounts. They are opened by themselves.

## Every service on one page

"Add account" shows the services by name. The page of each says in two or three steps what to do there first, opens the service's own page, and then asks for the address and that password.

- **An address tells the service.** Type a Yahoo address on the page for another service, and Yahoo's page takes over with what you typed. Correspo knows the addresses from a list it carries. It asks nobody, so nobody learns which address you typed.
- **A company's own domain** can be with anyone, so Correspo doesn't guess. Many companies are with Microsoft 365 or Gmail. "Another mail service" fills in the usual server names, and you can change them.
- **When a service refuses,** Correspo says what it can tell from the answer: a wrong password, an app password that is needed, or access that is switched off.

What each service wants, read on its own help pages on 26 December 2026:

| Service | Switch something on first? | Which password | Servers: incoming, outgoing |
|---|---|---|---|
| **Gmail** | No. 2-Step Verification has to be on for the password | [App password](https://myaccount.google.com/apppasswords) | `imap.gmail.com` 993, `smtp.gmail.com` 465 |
| **Yahoo** | No | [App password](https://login.yahoo.com/account/security), under External connections | `imap.mail.yahoo.com` 993, `smtp.mail.yahoo.com` 465 |
| **iCloud** | No. Two-factor authentication has to be on for the password | [App-specific password](https://account.apple.com), under Sign-In and Security | `imap.mail.me.com` 993, `smtp.mail.me.com` 587 |
| **Proton Mail** | [Proton Mail Bridge](https://proton.me/mail/bridge) has to run on this PC. It needs a paid plan | From Bridge, under Mailbox details | `127.0.0.1` 1143, `127.0.0.1` 1025 |
| **AOL** | No | [App password](https://login.aol.com/account/security) | `imap.aol.com` 993, `smtp.aol.com` 465 |
| **Fastmail** | No. The Basic plan doesn't allow it | [App password](https://app.fastmail.com/settings/security) | `imap.fastmail.com` 993, `smtp.fastmail.com` 465 |
| **GMX** | Yes, [under POP3 & IMAP](https://support.gmx.com/pop-imap/toggle.html) | App password, or the normal one if GMX offers none | `imap.gmx.com` 993, `mail.gmx.com` 587. For gmx.net, gmx.de, gmx.at and gmx.ch the same names with `gmx.net` |
| **WEB.DE** | Yes, [under POP3/IMAP](https://hilfe.web.de/pop-imap/einschalten.html) | App password, or the normal one if WEB.DE offers none | `imap.web.de` 993, `smtp.web.de` 587 |
| **mail.com** | Yes, [under POP3 & IMAP](https://support.mail.com/pop-imap/toggle.html). Premium plan only | The normal one | `imap.mail.com` 993, `smtp.mail.com` 587 |
| **mailbox.org** | No | The normal one. With a second step at sign-in, one made [for mail programs](https://kb.mailbox.org/en/private/security-privacy-article/email-app-passwords) | `imap.mailbox.org` 993, `smtp.mailbox.org` 465 |
| **Posteo** | No | The normal one | `posteo.de` 993, `posteo.de` 465 |
| **Yandex** | Yes, [under Email clients](https://mail.yandex.com/#setup/client) | [App password](https://id.yandex.com/security/app-passwords) of the type Mail | `imap.yandex.com` 993, `smtp.yandex.com` 465 |
| **Zoho** | Yes, IMAP Access under Mail Accounts. Newer free plans don't have it | The normal one. With a second step at sign-in, an app password | `imap.zoho.com` 993, `smtp.zoho.com` 465. Companies: `imappro` and `smtppro`. Elsewhere the end changes, such as `zoho.eu` |

Ports 993 and 465 are encrypted from the first byte (TLS). The others begin plain and are encrypted before anything is said (STARTTLS). Correspo never sends a password without encryption.

**Tuta and HEY** let no other program in, so Correspo says that as soon as such an address is typed.

### Worth knowing

- **Gmail.** A passkey alone isn't enough: Google offers app passwords only with 2-Step Verification, and not when that knows only security keys, for most accounts of a company or school, or with Advanced Protection. Changing the Google password ends them all.
- **Gmail and blind copies.** Gmail files what you send by itself, and its copy in Sent doesn't show who was in Bcc. Look before you send, or keep a note.
- **Gmail and a second address.** Under "Also send from", an address has to be confirmed in Gmail's own settings first. Gmail doesn't refuse one it doesn't know. It sends from your main address in its place.
- **Large attachments in a draft.** Everywhere except Microsoft 365 and Outlook.com a draft is stored whole each time. With more than 2 MB of files it goes to the mailbox every ten minutes while you write, and as soon as you close it.
- **iCloud.** The incoming server wants the name before the @, the outgoing one the whole address. Correspo does both. Enter the iCloud address, not the address of your Apple account if that is another one. Changing the Apple password ends the passwords you made.
- **Yahoo and AOL** decide for themselves which accounts may make an app password. Yahoo advises a browser you have used there for some days, and no private window.
- **GMX, WEB.DE and mail.com** switch the access off again when nobody uses it for a long time. GMX gives the same answer to a wrong password and to access that is off, so Correspo names both. Yandex does too.
- **Zoho** keeps accounts in several places. The page asks which: the web address shows it when your mail is open.

### Proton Mail

Proton encrypts mail itself, so no program can fetch it from Proton directly. [Bridge](https://proton.me/support/imap-smtp-and-pop3-setup) decrypts it on your PC and passes it on there. Between Correspo and Bridge nothing leaves the PC.

- Bridge shows a certificate it made itself. Windows can't vouch for it. Correspo accepts such a certificate only from `127.0.0.1`, which is always this PC, remembers it at the sign-in, and accepts no other afterwards. If you install Bridge anew, Correspo asks you to sign in again.
- Bridge has to be running. If it isn't, Correspo says so. While Bridge starts it refuses everybody, so Correspo asks again after a minute.
- Other ports, set in Bridge under Advanced settings, go under "Server settings".
- An address of your own domain at Proton works too. Choose Proton Mail in the list, because the address alone doesn't tell.

### Outlook.com and Hotmail

Microsoft has let no program in with a password since [16 September 2024](https://support.microsoft.com/office/c5d65390-9676-4763-b41f-d7986499a90d), app passwords included. You sign in on Microsoft's own page, and for that Microsoft has to know Correspo. **The company's registration doesn't do it:** it lets in that company's people only. So there is one more step, once:

1. Open [App registrations in Microsoft Entra](https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade) and choose **New registration**. This takes a work, school or Azure account. A private Microsoft account alone isn't enough.
2. Name it **Correspo** and choose **Personal accounts only**. Under Redirect URI choose **Public client/native (mobile & desktop)** and enter `http://localhost`. Then choose **Register**.
3. In Correspo choose Outlook.com, paste the **Application (client) ID** and continue.

The ID isn't secret. The same one works for every private address and for everybody you give it to. A later version is meant to bring one along, and then nobody sees this step.

## Gmail on Google's own page: switched off

Correspo can also sign in to Gmail on Google's page, without any password in Correspo. That way is switched off, because Google lets a program use it for everybody only after a long approval. The switch is **`GoogleSignIn`** in `src\Correspo.App\Correspo.App.csproj`. While it is `false`, nothing in Correspo mentions that page. The code stays, and the checks run it with the switch on.

An account that was added on Google's page before goes on working for as long as Google accepts its sign-in. When Google wants a new one, Correspo asks for an app password, and mail, drafts and settings stay.

## What is different from Microsoft 365

- **Labels.** A Gmail email can carry several labels. Correspo shows it once, in the folder that fits best, and keeps all its labels.
- **Sent mail.** Gmail keeps the sent copy itself. With other services Correspo puts one there.
- **Follow-up dates.** Gmail and other mail servers keep only the flag. The date and the reminder stay on this PC.
- **Not available:** calendar, contacts from the service, rules, automatic replies, recall and sending later. Those buttons are greyed out and say why.

## Tested, and still open

Everything above is checked against mail servers that run inside the test. They break off, answer nothing and lose messages on purpose. On 24 December 2026 Correspo also said hello to the real servers of Gmail, iCloud, Fastmail, GMX and Yahoo. All of them were encrypted, trusted and offered the sign-in that Correspo uses. Nobody signed in. The refusals in the tests use the words those services send.

Only your own mailbox can show the rest:

- Whether each service still wants exactly what its help page says. For Yahoo, iCloud, AOL, Proton Mail, Outlook.com, GMX, WEB.DE, mail.com, mailbox.org, Posteo, Yandex, Fastmail and Zoho no real sign-in has been tried.
- Whether a private Microsoft account gets everything on Microsoft's page: mail, calendar, contacts, rules and automatic replies. Its documentation says so.
- How the real Bridge behaves with a large mailbox, and that it files the sent copy itself. Correspo looks for that copy before it stores its own.
- How long the first look at a large mailbox takes. Google limits how much a mail program may fetch in a day.
- Whether Gmail keeps the mark by which Correspo recognises its own sent message. If it doesn't, a message whose confirmation got lost stays marked as uncertain, and you decide. It never goes twice on a guess.
- Whether "All Mail", "Bin" and "Spam" are visible to mail programs. In Gmail's settings, under Labels, each needs a tick at "Show in IMAP". Correspo says so if one is missing.

## Sending from another address

Preferences, Accounts, "Also send from" adds addresses such as a shared one. Correspo can't give the permission for it: the mail service decides, and a refusal is shown with the draft kept. A company signature may give such an address its name.

## Signing in again

When a service wants a new sign-in, the status bar says so and offers it. Servers you change there count at once. Nothing is lost meanwhile. Drafts, and mail that waits to be sent, are kept on this PC until then.

## Removing an account

"Remove from this PC" deletes the sign-in, the local copy of its mail, its drafts and the words learned from its mail here. Nothing changes in the mailbox itself, and drafts that are in it stay there. Correspo asks first and says that a draft which hasn't reached the mailbox is lost.

## Where it is kept

`%LOCALAPPDATA%\Correspo\accounts` holds the list, and a folder for each account. From the second account on, the mail, drafts and Outbox of all are in the folder `together`. Passwords and tokens are encrypted by Windows for your Windows account, and stand in no settings file and no log.

## Sources

The services' own pages, read on 26 December 2026 unless something else is said.

- **Gmail:** [app passwords](https://support.google.com/accounts/answer/185833), [IMAP and its servers](https://support.google.com/mail/answer/7126229)
- **Outlook.com:** [the end of passwords](https://support.microsoft.com/office/c5d65390-9676-4763-b41f-d7986499a90d), [registering a program](https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app), [account types](https://learn.microsoft.com/en-us/entra/identity-platform/supported-accounts-validation), [which permissions private accounts have](https://learn.microsoft.com/en-us/graph/permissions-reference)
- **Yahoo:** [servers](https://help.yahoo.com/kb/SLN4075.html), [app passwords](https://help.yahoo.com/kb/SLN15241.html)
- **iCloud:** [servers and names](https://support.apple.com/en-us/102525), [app-specific passwords](https://support.apple.com/en-us/102654)
- **Proton Mail:** [Bridge](https://proton.me/support/imap-smtp-and-pop3-setup), [ports](https://proton.me/support/port-already-occupied-error), [encryption](https://proton.me/support/comprehensive-guide-to-bridge-settings), [its certificate](https://proton.me/support/bridge-ssl-connection-issue), [its password](https://proton.me/support/bridge-imap-login-failed)
- **AOL:** [other programs](https://help.aol.com/articles/how-do-i-use-other-email-applications-to-send-and-receive-my-aol-mail), [app passwords](https://help.aol.com/articles/create-and-manage-app-password). Read as excerpts of a search, because the pages don't open for programs
- **Fastmail:** [servers](https://www.fastmail.com/help/articles/1500000278342), [app passwords](https://www.fastmail.com/help/articles/360058752854)
- **GMX:** [switching it on](https://support.gmx.com/pop-imap/toggle.html) and [in German](https://hilfe.gmx.net/pop-imap/einschalten.html), servers for [gmx.com](https://support.gmx.com/pop-imap/imap/server.html) and [gmx.net](https://hilfe.gmx.net/pop-imap/imap/imap-serverdaten.html), app passwords [in English](https://support.gmx.com/security/2fa/application-specific-passwords.html) and [in German](https://hilfe.gmx.net/sicherheit/2fa/anwendungsspezifisches-passwort.html)
- **WEB.DE:** [switching it on](https://hilfe.web.de/pop-imap/einschalten.html), [servers](https://hilfe.web.de/pop-imap/imap/imap-serverdaten.html), [app passwords](https://hilfe.web.de/sicherheit/2fa/anwendungsspezifisches-passwort.html)
- **mail.com:** [switching it on](https://support.mail.com/pop-imap/toggle.html), [servers](https://support.mail.com/pop-imap/imap/server.html)
- **mailbox.org:** [servers](https://kb.mailbox.org/en/private/e-mail/e-mail-configuration/), [app passwords](https://kb.mailbox.org/en/private/security-privacy-article/email-app-passwords)
- **Posteo:** [Mozilla's list](https://autoconfig.thunderbird.net/v1.1/posteo.de), because Posteo's own help doesn't open for programs
- **Yandex:** [other programs](https://yandex.com/support/mail/mail-clients/others.html)
- **Zoho:** [IMAP](https://www.zoho.com/mail/help/imap-access.html), [servers by place](https://www.zoho.com/mail/help/adminconsole/autodiscovery-settings.html), [app passwords](https://help.zoho.com/portal/kb/articles/generate-an-app-specific-password)
- **Tuta and HEY:** [Tuta](https://tuta.com/support), [HEY](https://help.hey.com/article/719-can-i-use-hey-to-check-my-other-email-accounts)
- Which domains belong to which service: [Mozilla's lists](https://autoconfig.thunderbird.net/v1.1/), one for each domain, except Yahoo's, where the names of its country sites were added
