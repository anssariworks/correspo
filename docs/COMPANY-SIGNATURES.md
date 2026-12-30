# Company signatures

Many companies give everybody one signature: a fixed layout, with each person's name, title and number filled in from the company directory. Correspo can use such a signature. It is one small file, and nobody has to fill anything in.

## Adding one

- **In Correspo:** Preferences, Signatures, "Import…", then choose the file. It signs new messages, replies and forwards for every account it covers.
- **For many people at once:** start Correspo once with `--company-signature "<file>"`.

Correspo shows it filled in with your own details, and it can be removed again. Your own signatures stay as they were, and each account can still use another one.

**The line above it.** "Best wishes," stands above a company signature, with one empty line in between. Preferences, Signatures has a field for it: write something else, or empty it for nothing. A line that you changed in a message stays as you wrote it.

**Changing it by hand.** Preferences, Signatures has the same tools for it as for your own signatures. From the first change on it is your version, for that address: your name, title and numbers no longer follow the directory, and the page says so. "Use the original" goes back to the company's. In a single message, double-click the signature to write into it. That changes this message only.

## What Correspo promises

1. **Correspo never changes the layout by itself**, not by a space. No colours, sizes or dark-mode styles are added.
2. **The details come from the directory.** Correspo asks Microsoft 365 for your name, title, mobile number and address, keeps the answer for a day and uses the last one while you are offline. That ends when you change the signature by hand, and begins again with "Use the original".
3. **The address in From decides.** Change From, and the signature changes with it or goes.
4. **A shared address never shows a person.** Its name comes from the file, in the signature and in From.
5. **It is there once,** above the quoted email, also after a draft was closed and opened again.
6. **Pictures stay links.** They are neither attached nor embedded.
7. **It doesn't change by accident.** Inside a message it is one piece until you double-click it. It can also be taken out as a whole.

If the directory can't be reached and was never reached before, the message has no signature rather than a wrong one, and Correspo says so.

## The file

`company-signature-sample.json` in this folder is a complete example of an invented company. The parts:

| Part | Meaning |
|---|---|
| `correspoSignature` | Always `1`. |
| `id`, `name` | A short id in small letters, digits and hyphens, and the name people see. A file with the same id replaces the earlier one. |
| `people` | The company's domains. Everybody who writes from one signs with their own details. |
| `html` | The layout, as one text or as lines. Lines are joined with nothing between them. |
| `{{NAME}}`, `{{TITLE}}`, `{{MOBILE}}`, `{{EMAIL}}` | Places that Correspo fills in. |
| `optional` | Parts that fall away without a value. `"M": "MOBILE"` removes everything between `<!--M-->` and `<!--/M-->` for somebody without a mobile number. |
| `values` | Places of your own. A number that shrinks when something is missing (`number`, `less`), a text that changes (`text`, `without`), or a copy without some characters (`copy`, `drop`). |
| `text` | The same signature for people who read plain text. A line whose value is missing is left out. |
| `addresses` | Shared addresses with a name of their own, and a `note` that Correspo shows before such an address is used. |

Correspo refuses a file with a script, a form, or a link that isn't `https`, `mailto` or `tel`, and says what is wrong with it.

## Before it goes to clients

Send these to addresses of your own only.

1. A new message, a reply and a forward: exactly one signature each, above the quote.
2. Somebody without a mobile number: no empty line, and a logo as tall as the text.
3. Close a draft and open it again: still one.
4. Look at the result in Outlook, in Gmail and on a phone, each in light and dark.
5. A message from a shared address: no person's name anywhere, From included.
6. If the mail server adds a signature of its own to a shared address, switch that rule off first. Otherwise the mail has two.

A draft that is begun here can be finished in Outlook. If the signature comes back changed from there, Correspo says so above the draft.
