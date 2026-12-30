---
name: Correspo
description: A calm Windows mail program that files correspondence by subject, in neutral greys with one accent.
colors:
  paper: "#FFFFFF"
  parent: "#FCFCFC"
  column-hover: "#FAFAFA"
  bar: "#F7F7F7"
  canvas: "#F0F0F0"
  tabs: "#EBEBEB"
  field: "#F3F3F3"
  search: "#EEEEEE"
  row-hover: "#F7F7F7"
  hover: "#EFEFEF"
  pick: "#E3E3E3"
  chosen: "#CFCFCF"
  menu: "#EDEDED"
  line: "#DDDDDD"
  part-line: "#C9C9C9"
  ink: "#212121"
  sub: "#575757"
  accent-fill: "#002EE3"
  on-accent: "#FFFFFF"
  accent: "#002EE3"
  accent-mark: "#002EE3"
  flag-tint: "#FFDF64"
  flag: "#E4101C"
  problem: "#B10010"
  warn: "#814A06"
  archive-green: "#13643E"
  reply-purple: "#8031A8"
  forward-blue: "#1158A2"
  close-red: "#E81123"
  paper-dark: "#050403"
  parent-dark: "#0A0908"
  column-hover-dark: "#0C0B0A"
  bar-dark: "#0F0E0D"
  canvas-dark: "#030302"
  tabs-dark: "#040302"
  field-dark: "#161615"
  search-dark: "#1F1E1D"
  row-hover-dark: "#100F0E"
  hover-dark: "#1B1A19"
  pick-dark: "#292828"
  chosen-dark: "#464545"
  menu-dark: "#1C1C1B"
  line-dark: "#2C2B2A"
  part-line-dark: "#484847"
  ink-dark: "#F0F0F0"
  sub-dark: "#B4B4B3"
  accent-dark: "#437BFF"
  accent-mark-dark: "#124EFF"
  flag-tint-dark: "#201704"
  flag-dark: "#FF3B30"
  problem-dark: "#FF9587"
  warn-dark: "#F1BC69"
  archive-green-dark: "#69CD9A"
  reply-purple-dark: "#CF9FF3"
  forward-blue-dark: "#78B8F3"
typography:
  subject:
    fontFamily: "Segoe UI"
    fontSize: "20px"
    fontWeight: 600
    lineHeight: "28px"
  title:
    fontFamily: "Segoe UI"
    fontSize: "16px"
    fontWeight: 600
  body:
    fontFamily: "Segoe UI"
    fontSize: "14px"
    fontWeight: 400
  secondary:
    fontFamily: "Segoe UI"
    fontSize: "13px"
    fontWeight: 400
  caption:
    fontFamily: "Segoe UI"
    fontSize: "12px"
    fontWeight: 400
rounded:
  icon-button: "6px"
  segment: "7px"
  control: "10px"
  send: "14px"
  panel: "15px"
spacing:
  x1: "4px"
  x2: "8px"
  x3: "12px"
  x4: "16px"
  x5: "20px"
  x6: "24px"
  x8: "32px"
components:
  button-primary:
    backgroundColor: "{colors.accent-fill}"
    textColor: "{colors.on-accent}"
    rounded: "{rounded.control}"
    padding: "6px 16px"
    height: "36px"
  button-quiet:
    backgroundColor: "{colors.field}"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
    padding: "6px 12px"
    height: "36px"
  button-icon:
    textColor: "{colors.ink}"
    rounded: "{rounded.icon-button}"
    size: "32px"
  button-icon-hover:
    backgroundColor: "{colors.hover}"
  search-field:
    backgroundColor: "{colors.search}"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
    height: "34px"
  message-row:
    backgroundColor: "{colors.paper}"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
    height: "92px"
  message-row-hover:
    backgroundColor: "{colors.row-hover}"
  message-row-flagged:
    backgroundColor: "{colors.flag-tint}"
  attachment:
    backgroundColor: "{colors.field}"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
    padding: "5px 8px 5px 10px"
  menu:
    backgroundColor: "{colors.menu}"
    textColor: "{colors.ink}"
    rounded: "10px"
    padding: "5px 1px"
---

# Design System: Correspo

This is the one place for how Correspo looks and behaves. It describes version 1.4.0. "Owner" is the person who designs and directs Correspo; the dates say when something was decided.

**How to read it.**

- Every number is in the units Windows uses for a screen at 100 percent. At 150 percent Windows makes everything one and a half times as large, and Correspo follows.
- Two numbers with a stroke, such as 36 / 32, are the roomy size and the Compact size. Roomy is the standard. Compact is a choice in Preferences.
- Two colours side by side are for the light theme (Light) and the dark theme (Coal), both with the first accent (Cobalt).
- Names in `this type` are the names used in the program's code. You can skip them. Whoever builds needs them.
- **Decided, not built yet** marks a decision that the program doesn't follow yet. There is none at the moment.
- Where the program breaks a rule of its own, the rule stands here and the break stands in the list near the end.

## Overview

**Creative North Star: "A well-kept filing cabinet"**

Correspo is a mail program for somebody whose work lies in long exchanges about named projects. The folders are the subjects. The list of emails is flat and complete. The email itself gets the most room. All three are on the screen at the same time, so nobody has to go into something and come out again.

The first plan says it in three sentences: Foldera determines how Correspo feels, Outlook determines how email works, and Correspo determines how email is organised.

The look is quiet on purpose. Almost everything is a shade of grey made from the page's own colour. One accent colour says "this is unread", "this is chosen" or "this is the button to press". There are no shadows, hardly any outlines and nothing that decorates. The room between things does the work that lines and boxes do elsewhere.

**Key Characteristics:**

- Neutral greys, and one accent that is shown exactly as it was picked
- No shadows, and shades instead of outlines
- Generous room: rows 92 high, bars 48 high, every distance from one grid
- Everything in an email is always shown in full, and nothing is folded away
- Small, short movements, and none at all when they are switched off
- Plain words that say what happened and what to do next

### Rules above all others

These win against every other rule in this document, and against every new idea, whoever had it.

| Rule | What it means | From |
|---|---|---|
| **The Nothing Hidden Rule** | Nothing in an email is ever folded, collapsed or hidden, neither read mail nor quoted text. "Fold what you have read" was refused for good. | Owner, 28 December 2026 |
| **The All At Once Rule** | Folders, list and email are visible together. No fourth column, no tree that cascades, no page that replaces another. | The first plan |
| **The Planned Rule** | A new part looks as if it had been there from the start. Nothing is squeezed in or bolted on. | Owner, 22 December 2026 |
| **The Newest First Rule** | Lists of mail run from the newest to the oldest. New mail never moves the list, what is chosen, or the email that is open. | The first plan |
| **The Alt Rule** | The Alt key by itself does nothing. Alt+Left goes back and Alt+Right goes forward, as in every browser and in Foldera. Alt+F4, Alt with the number pad and Ctrl+Alt still work, because they belong to Windows. | Owner, 22 and 29 December 2026 |
| **The No Outline Rule** | Panes, menus, drop-down lists, tips, selectors and search fields have no outline. Their shade alone says where they are. | Owner, 23, 26 and 27 December 2026 |
| **The No Shadow Rule** | Nothing casts a shadow, Windows' own menus included. | Owner, 28 December 2026 |
| **The Exact Accent Rule** | A filled button has the accent exactly as it was picked, never a washed-out version of it. | Owner, 22 December 2026 |
| **The Foldera First Rule** | Whatever would open File Explorer opens Foldera, and Explorer only where Foldera is missing. | Owner, 22 December 2026 |
| **The Light Rule** | A new part costs next to nothing: it is loaded when it is used, does nothing in the background, and asks nothing online. | Owner, 27 December 2026 |
| **The Existing Wheel Rule** | The best tool that already exists comes first, used in one way across the whole program. Something of our own comes last. | Owner, 28 and 29 December 2026 |
| **The Root Cause Rule** | A fault is repaired where it begins. A stopgap is never called a repair. | Owner, 28 December 2026 |

For important design decisions the owner sees labelled options side by side, A, B and C, and picks one. Routine decisions are made and built (owner, 22 December 2026).

## Colors

The page is white or nearly black, everything around it is a slightly stronger grey, and one colour stands out.

### How the colours are made

Nobody picks the greys one by one. The user picks a main shade and an accent, and `Palette.cs` works out the rest. A grey is the main shade with a small part of black in it, or of white in a dark theme. That is why every theme has the same steps, and why a change belongs in the recipe and never in a single window.

**The Grey Means State Rule.** Pointing, pressing and choosing are shades of grey. The accent never colours a ground, except where something is filled with it completely.

### Grounds

| Name | Light | Coal | For | Not for |
|---|---|---|---|---|
| `Paper` | #FFFFFF | #050403 | The page: the pane in use, the email, the text being written, dialogs | A pane at rest |
| `Parent` | #FCFCFC | #0A0908 | A pane at rest | Buttons or fields |
| `ColumnHover` | #FAFAFA | #0C0B0A | A pane under the pointer | Rows |
| `Bar` | #F7F7F7 | #0F0E0D | The command bar, the chosen tab, the line at the bottom | The page |
| `Tabs` | #EBEBEB | #040302 | The title bar behind the tabs | Anything below it |
| `Canvas` | #F0F0F0 | #030302 | The ground behind a page that stands free | Panes |
| `Field` | #F3F3F3 | #161615 | Quiet buttons, attachments, the day buttons | Search fields |
| `Notice` | #F3F3F3 | #161615 | A message above an email that only informs | Warnings |
| `NoticeWarn` | #F2EDE6 | #2B2113 | A message above an email that warns | News without a risk |
| `Search` | #EEEEEE | #1F1E1D | A search field, and a field for a date or a time, at rest. `SearchOver` and `SearchOn` are one and two steps stronger, under the pointer and while typing | Other fields |
| `Top` | #DBDBDB | #262524 | The search field in the title bar, with the same two steps | Anything else |
| `Menu` | #EDEDED | #1C1C1B | Menus, drop-down lists, tips, suggestions, every small window over the page | Panes |

### States

| Name | Light | Coal | For |
|---|---|---|---|
| `RowHover` | #F7F7F7 | #100F0E | An email under the pointer. Gentler than the open one, always |
| `Hover` | #EFEFEF | #1B1A19 | A button under the pointer, and the open email when it is outlined |
| `Pick` | #E3E3E3 | #292828 | A button while it is pressed, the chosen place in the side panel, the open email when it is shaded |
| `Chosen` | #CFCFCF | #464545 | Something chosen that already lies on a grey, such as a name among the recipients |

`HoverVeil` and `PickVeil` are the same two strengths as a thin veil. They are for something that may lie on a grey already, so that the change is still seen there.

### Lines

| Name | Light | Coal | For |
|---|---|---|---|
| `Line` | #DDDDDD | #2C2B2A | Between rows, under the lines of a draft, between bars |
| `MenuLine` | #C9C9C9 | #353534 | Between groups in a menu |

### Words

| Name | Light | Coal | For | Not for |
|---|---|---|---|---|
| `Ink` | #212121 | #F0F0F0 | Everything that is read | Decoration |
| `Sub` | #575757 | #B4B4B3 | What stands back: times, counts, explanations, the shortcut in a menu | Something that has to be noticed |

### The accent

The accent has three forms, and mixing them up is the most common mistake.

| Name | Light | Coal | For | Not for |
|---|---|---|---|---|
| `AccentFill` | #002EE3 | #002EE3 | Everything that is filled: Send, Save changes, the chosen part of a selector, badges, ticked boxes, switches, sliders, today | Words or thin lines on a page |
| `OnAccent` | #FFFFFF | #FFFFFF | Words and icons on it. White or black, whichever reads better | Anywhere else |
| `Accent` | #002EE3 | #437BFF | Words and thin icons in the accent: the name of an unread sender, a count, a link, the icon of the place on show | A ground |
| `AccentMark` | #002EE3 | #124EFF | Thin marks: the ring of the keyboard, the bar of an unread email, the line around the open email, the line between two panes | Words |

In a light theme all three are often the same blue. In a dark theme the words are lighter, because a deep blue on black can't be read. They keep their hue and are never made pale by mixing in white (owner, 26 December 2026).

**The One Voice Rule.** On a quiet screen the accent marks what is unread, what is on show and the one main button. If a fourth thing wants it, one of the other three has to give it up.

The accents to choose from are Cobalt #002EE3 (the first one), Ocean #1976D2, Lagoon #008B8B, Forest #259157, Olive #829324, Amber #C77A0E, Coral #DC6048, Rose #CB4477, Orchid #AB52C8, Iris #6957DF, Slate #637998, Chalk #F3F2ED and Ink #111111, or any colour of one's own.

The main shades are:

- **Light:** Light #FFFFFF (the first one), Mist #EFF2F5, Sand #F7F2E9, Ice #E8EFF8, Sage #E7EFEA, Pearl #F6F4FA, Blush #F9E8EA, Peach #FCEEDF, Mint #DDF3EE, Cloud #DBE2EA
- **Dark:** Coal #050403 (the first one), Black #101113, Dark #1D1F23, Graphite #292C31, Navy #172233, Dusk #34333F, Pine #102521, Plum #29192C, Mocha #2C221F, Steel #303C49

"Match Windows" is the start value. It takes Light or Coal, as Windows is set. Cobalt, Light and Coal were chosen by the owner on 26 December 2026.

### Colours with a fixed meaning

| Name | Light | Coal | Means | Not for |
|---|---|---|---|---|
| `FlagTint` | #FFDF64 | #201704 | A flagged email. Its whole row is yellow, and stays yellow under the pointer (#F5D660, #2C2412) and when it is open (#E9CC5C, #3C3423) | Any other highlight. Yellow means flagged and nothing else |
| `Flag` | #E4101C | #FF3B30 | The flag itself | Words |
| `Problem` | #B10010 | #FF9587 | Something failed or is overdue, and the word "Draft" | Decoration |
| `Warn` | #814A06 | #F1BC69 | Be careful: a clash in the calendar, a sender who is not who they seem | Failures |
| `CloseRed` | #E81123 | #E81123 | The ground of what deletes, cancels or closes, only under the pointer or the keyboard. #B50D1B while pressed | Anything at rest |
| `ReplyPurple` | #8031A8 | #CF9FF3 | Reply and Reply All, in every theme | Anything else |
| `ForwardBlue` | #1158A2 | #78B8F3 | Forward, and Move | Links |
| `ArchiveGreen` | #13643E | #69CD9A | Archive, and "all is well", such as a tick | A button's ground |

**The Red On Approach Rule.** Nothing that deletes is red beforehand. It turns red when the pointer is on it, with white words (owner, 27 December 2026). Red words for a state, such as an overdue flag, are something else and are allowed.

**One exception:** the word "Draft" is red at rest, though a draft is no failure. It is found quickly that way, and Outlook does the same (owner, 29 December 2026).

**The Purple Arrow Rule.** Reply All keeps its purple double arrow in every theme, because people find it by its colour.

An invitation nobody has answered is striped with two greys (#DADADA and #EAEAEA, in Coal #343433 and #222120), slanted and five units wide each (owner, 26 December 2026).

### Colours of people, categories and files

- **People without a picture** get one of eight soft hues, worked out from their address, so a person always has the same one. It is mixed into the page at 20 percent in light and 34 percent in dark.
- **Categories** are a round dot of 8, and a row shows three at most. Red #D6424B, Orange #E8872D, Yellow #D9B300, Green #3E9B4F, Blue #3B7DD8 and Purple #8A5CC7 are the usual ones.
- **Files** have the colour people know from their program: PDF #D13438, Word #2B7CD3, Excel #21A366, PowerPoint #D35230, pictures and videos #8661C5, compressed folders #C19C00.
- **The circle on the taskbar** is red #D13438 while there is unread mail. It has no number (owner, 28 December 2026).

### What has to be readable

| What | At least | In Light | In Coal |
|---|---|---|---|
| `Ink` on the page | 4.5 to 1 | 16.1 | 18.0 |
| `Sub` on the page | 4.5 to 1 | 7.2 | 9.9 |
| `Accent` on the page | 4.5 to 1 | 8.4 | 5.4 |
| `Accent` on the strongest greys, only for something short and strong such as a count | 3 to 1 | 6.6 | 3.9 |
| Words on a filled button | 4.5 to 1 | 8.4 | 8.4 |
| Words on a flagged row | 4.5 to 1 | 12.3 | 15.5 |
| `AccentMark` against the page, the bars and a field | 3 to 1 | 7.1 | 3.1 |

The automatic checks hold `Ink`, `Sub` and `Accent` to 4.5 to 1 on the page, the bars and the greys for pointing and choosing, in every combination of the 20 main shades and 13 accents, and with some deliberately awkward colours besides. The area "Preferences" does that, and "Foundations" looks at the fills, rings and marks. The figures above were worked out anew for this document with the same recipe.

## Typography

**Font:** Segoe UI, for everything in the program.
**Icons:** Segoe Fluent Icons, and Segoe MDL2 Assets on a Windows without it.
**Raw text, such as the source of an email:** Cascadia Mono, then Consolas.

**Character:** The same letters as Foldera and Windows. The owner compared a newer cut with Foldera's text on 22 December 2026 and chose Segoe UI with Windows' own smoothing. Nobody changes how the letters are smoothed.

### Sizes

| Name | Size | Weight | For |
|---|---|---|---|
| Subject | 20, line 28 | Semi-bold | The subject above an email, the heading of a page in Preferences, the title of an event |
| Title | 16 | Semi-bold | The title of a pane or a question, a section in Preferences |
| Body | 14 | Normal | Buttons, rows in the side panel, menus, fields |
| Secondary | 13 | Normal | Previews, explanations, the labels To, Cc and Subject, the words on day headings |
| Caption | 12 | Normal | The line at the bottom, tips, counts, times |

**The Two Weights Rule.** There is normal and semi-bold, and nothing else. Bold and light don't occur in the program itself.

**The Five Sizes Rule.** A new part takes one of the five sizes. The name in a message row is the one planned exception: it is 15, because it is what the eye looks for first.

Names and subjects in the message list are always semi-bold. Whether an email is unread is said by the colour of the name, a bar and a dot, never by the weight alone.

Text that doesn't fit ends in three dots, and pointing at it shows the whole. Names of files are the exception. They are shown whole, on several lines where needed, and only a name of more than 180 characters is shortened, in its middle.

Windows' own text size is followed from 100 to 225 percent. The checks look at 150 and 200 percent.

The text of an email being written starts at 12 points. Its font belongs to the writer, not to this design. Only fonts the PC really has are offered (owner, 28 December 2026).

## Layout

### The grid

Every distance comes from one row of steps: **4, 8, 12, 16, 20, 24, 32** (`Space`). Close together means "belongs together", far apart means "something new begins".

- 4 between two buttons that belong together
- 8 between an icon and its word in a tight place, and between the panes
- 12 between an icon and its word (8 in Compact)
- 16 between two groups (12 in Compact)
- 24 and 32 at the sides of a page

A heading has more room above it than below it, so that it belongs to what follows.

### Sizes

| Part | Roomy | Compact | Name |
|---|---|---|---|
| Title bar | 48 | 42 | `TitleBar` |
| Command bar | 48 | 40 | `CommandBar` |
| Button in a bar or a dialog | 36 | 32 | `Command` |
| Room at the sides inside a button | 12 | 9 | `ButtonPad` |
| The same in a filled button | 16 | 13 | |
| Between two buttons | 4 | 2 | `ButtonGap` |
| Icon button | 32 | 28 | `IconButton` |
| Icon | 16 | 16 | `Glyph` |
| Row in the side panel | 36 | 28 | `SidebarRow` |
| Row of a subject | 38 | 30 | `SubjectRow` |
| Row of an email | 92 | 52 | `MessageRow` |
| Row in a menu | 34 | 26 | `MenuRow` |
| Field | 34 | 28 | `Field` |
| Inner edge of a pane | 16 | 12 | `Pane` |
| Side of the open email | 24 | 16 | `ReaderSide` |
| Top of the open email | 20 | 14 | `ReaderTop` |
| Line at the bottom | 32 | 32 | |

Compact also leaves the preview out of the message list. It makes things lower. Only the three lines of an email get smaller, from 15, 14 and 13 to 14, 13 and 12.

### The window

From top to bottom: the title bar with the tabs and the search, the command bar, the panes, and the line at the bottom. From left to right: the accounts (only with two or more), the side panel with places and subjects, the list, and the email.

- The window starts at 1480 × 900. The smallest is 720 × 460.
- The side panel starts 300 wide and can be 190 to 520. The list starts at 376 and can be 280 to 720. The email always keeps at least 400, where the window has it.
- The panes stand 8 from the edge of the window and 8 from each other, with corners of 15.
- The search for all mail is up to 520 wide. It gives way down to 240 before the tabs do.
- The chosen tab and the command bar below it are one surface without a line between them.

**The Panes Breathe Rule.** A pane is `Parent` at rest, `ColumnHover` under the pointer and `Paper` while it is used. That is how one sees where the keyboard is, without an outline. Preferences can bring outlines back.

### When it gets narrow

Words go first and things go last. In the command bar the words leave group by group, then whole buttons move into More, and the commands used least go first. Nothing ever becomes unreachable, and nothing is cut in half.

## Elevation & Depth

Correspo is flat. There are no shadows anywhere, and Windows' own shadows are taken off menus and drop-down lists too.

What lies over something else is told apart by its shade. From the back to the front in a light theme: title bar, window, pane at rest, pane in use. A menu is `Menu`, which no page has.

**The Shade Not Shadow Rule.** If a new part can't be told from its surroundings, its shade is wrong. A shadow or an outline is never the answer.

Lines are allowed where they divide: between two rows, under a line of a draft, between groups in a menu. A day heading has none: its word and the room above it are enough (owner, 29 December 2026). A line around something is allowed in one place, the open email in the list, because the owner chose it from three looks.

## Shapes

| Part | Rounded | Straight |
|---|---|---|
| Buttons, rows, fields, attachments (`ControlRadius`) | 10 | 5 |
| The moving part inside a selector, rows of a suggestion, the square of a day (`SegmentRadius`) | 7 | 4 |
| Icon buttons | 6 | 6 |
| Panes | 15 | 0 |
| Send | 14 | 5 |
| Menus and lists that drop down | 10 | 10 |

A part inside another part has the smaller corner, so the two curves run side by side. Circles are only for people, for the dot of an unread email and for category dots.

### Icons

- They come from Windows' own icon font and are used by name (`Icons.cs`), so the same thing has the same icon everywhere.
- The standard size is 16. In the command bar the drawn arrows are 18, above an email 20.
- What the font lacks is drawn: Reply, Reply All and Forward, with a stroke of 1.7 that is round at the ends.
- **A sign with something added** follows the folder of Move: the font's own thin sign at 16, and at its lower right something small and solid with 1 of air around it. New mail and New event have a plus in a circle (owner, 29 December 2026).
- **The button of the accounts** is a solid person with three short lines beside it. They stand on the heights of the three lines of the sidebar's button, because both open something at the left (owner, 29 December 2026).
- Icons are outlines. The filled flag is the exception, and it means "this is flagged".
- An icon is never a letter, a sign from the keyboard or an emoji. The tools B, I, U, x² and Aa are the letters they change, and that is their meaning.
- In a menu the icons are quiet grey, and take the accent when the pointer is on the row (owner, 27 December 2026). A row with a tick has no icon.

**The flag has three forms.** A plain outline in the colour of the text is offered on a row. A red outline is the command. A filled red flag says that the email is flagged.

## Components

### The states of everything

| State | How it looks |
|---|---|
| At rest | Its own shade, or none |
| Under the pointer | One step greyer (`Hover`), at once and without a fade |
| Pressed | Two steps greyer (`Pick`) |
| Chosen | `Pick` in the side panel, the accent in a selector, one of three looks for the open email |
| Reached by the keyboard | A ring of 2 in `AccentMark` around everything small, a thin line around a row, and a short line under the words of a filled button, where a ring would not be seen (owner, 29 December 2026). Only when the last thing used was a key and never after a click |
| Switched off | 38 percent of its strength. A command says why in its tip |
| Waiting | What is there stays there. Only when it takes longer than 0.17 seconds something moves |
| Failed | A sentence in `Problem` that says what happened and what to do |

**The Reason Rule.** A command that can't be used says why when you point at it. It doesn't just turn grey.

### Buttons

- **Filled:** accent with black or white semi-bold words. One in a window, for the thing people came to do. At 90 percent strength under the pointer and 78 percent when pressed. The keyboard shows as a short line of 16 × 2 under the words.
- **Quiet:** words on `Field`, or on `Paper` where the ground is grey already. No outline.
- **Bare:** the buttons of the command bar. No ground until the pointer is there.
- **Icon button:** 32 × 32 with an icon of 16, corners of 6 and a ring of 2 for the keyboard. Its tip says its name and its shortcut.
- **Dangerous:** looks like its neighbours and turns red under the pointer.

### Fields and selectors

- **Search field:** grey, no outline, 34 high, a magnifier of 14 in front, a cross when there is something to clear. It gets greyer under the pointer and again while typing.
- **Fields for a date and a time** look like a search field: grey, no outline, corners of 10, greyer under the pointer and while typing. The month and the times that open have the menu's shade and no outline (owner, 29 December 2026). In that month the chosen day is a blue square and today a grey one, with the size and the corners of the squares beside the calendar. Where today is chosen, only the blue one shows. Its weeks begin where the calendar's do.
- **Other text fields** are Windows' own in the program's colours, 34 high.
- **Selector** (All, Inbox, Sent): a grey track on which a filled piece slides to the choice in 0.13 seconds.
- **Switch:** 38 × 20, filled with the accent when it is on.
- **Suggestions** open 4 or 5 below a field with the menu's shade, 34 high for each row. Tab takes the suggestion (owner's rule), and goes to the next field when there is nothing to take.

### Menus, pop-ups and tips

- `Menu` as the ground, corners of 10, no outline, no shadow, rows of 34, words of 14.
- The shortcut stands at the right in `Sub`, never in the pale colour Windows has for it.
- Groups are divided by `MenuLine`. What deletes stands last and turns red under the pointer.
- A tick says how things are now. Three dots at the end of a name mean that a question follows.
- A menu opens in place. It doesn't slide or fade.
- Tips have words of 12: first the name, then two spaces and the shortcut.

### The list of emails

One row has three lines beside a circle of 36 (28 in Compact):

1. The name, 15 and semi-bold
2. The subject, 14 and semi-bold, with the time at the right
3. The beginning of the text, 13 and quiet, with small signs at the right of 12

Inside a subject the second line shows the beginning of the text, because the subject would be the same on every row.

- **Unread:** the name and the time in the accent, a bar at the left edge and a dot of 7. The bar is also a button that switches between read and unread.
- **Overdue:** the name in red.
- **Flagged:** the whole row is yellow, with a red flag and the day it is due.
- **Under the pointer:** a gentle grey, and Flag and Delete appear above the time. They never hide the time.
- **Open:** `Hover` with a thin line in the accent. Preferences also offers the whole row filled with the accent, or a stronger grey without a line.
- Between two rows runs a line that begins where the words begin. It goes away beside a row that has a shade of its own.

**The Quiet Arrival Rule.** New mail, a refresh or a finished task never moves the row under the pointer, the choice or the scroll position.

**Day headings** are "Today", "Yesterday" and "Older". Each is a word of 13 in `Sub`, 36 high, 30 for the first one, without a line (owner, 28 and 29 December 2026). A list in which everything is older has no heading. The two groups of a search look the same: "In the email itself" and "Only in the quoted emails".

**What the time says in a row.**

| When | It says |
|---|---|
| Today | 16:25 |
| Yesterday | Mon 16:25 |
| In the last week | Fri 11:48 |
| This year | 12 Oct 16:25 |
| Earlier | 12 Oct 2025 |

In a narrow list the time falls away where there is a day.

**Subjects** are single rows of 38 with a folder, the name and a count of 12. The folder of the subject on show has the accent.

### The open email

- The subject is 20 and semi-bold. It is also the link to the whole correspondence, with the number of emails beside it.
- Reply, Reply All, Forward and More are 56 × 38, with an icon of 20. They stand beside the subject where there is room, and beside the sender otherwise.
- The sender has a circle of 40, the name in semi-bold and the address behind it in `Sub`. To, Cc and Bcc stand below. A long line opens with a click.
- **A message above the email** has corners like a button, words of 13 and its buttons at the right on `Paper`. Grey informs and brown warns. There is one message for each matter, and none that only says all is well.
- **In a dark theme** an email gets a dark page and light text. One button, a sun or a moon, shows its own colours. What is printed, saved, quoted or sent always has the original colours.

**Attachments** stand below the line that ends the header, when reading and when writing (owner, 27 December 2026).

- One is at least 46 high, on `Field`, with an icon of 20, the name in 13 and the size in 11.
- They stand 8 apart. **All of them are in sight, whatever room that takes**, because one that has to be scrolled to can be missed (owner, 29 December 2026). The text gives way to them down to its last lines. If that isn't enough, each takes one line of 30 without its size. After that they are 28 high and 4 apart with more of them side by side, and a long name loses its middle, never its end. The tip has the whole name.
- One click chooses, two clicks open. "Save all (3)" stands at the right end.
- **There is air of 12 between the attachments and the line above them, and air between them and the text** (owner, 28 December 2026).

### Writing

- A draft is one surface: addresses, tools and page have the same colour, and every line begins on the same edge, 24 from the side.
- Send is one tall piece, 84 wide and as tall as To, Cc and Subject together. Its foot holds the other times and shows only under the pointer.
- From, To, Cc and Subject are quiet labels of 13 in one column, each line 42 high with a thin line below. Bcc appears when it is wanted.
- "Saved" and the time stand at the end of the subject line, where the room for them is always kept. Nothing moves when they come and go (owner, 29 December 2026). At the top right are Delete, the button for a window of its own, and Close.
- Names are small grey pieces of 28 with a cross. An address nobody has seen in full stops Send once and shows itself.
- In a low window the lines above the tools scroll, and Send, the tools and some of the text always stay.

#### The writing tools

**All tools stand on one grid** (owner, 29 December 2026). Every tool is one square, every arrow is half a square, and the rows share their columns:

| Column | First row | Second row |
|---|---|---|
| 1, six squares | Font, size | Bold, italic, underline, strikethrough. Under the size: the small letters |
| 2, three squares | Capitals, clear | Highlight, text colour |
| 3, five squares | Bullets, numbers, indents | Alignment, line spacing, direction |
| 4, four and a half | Styles, quote, undo, redo | Paste, cut, copy, format painter |

| Part | Value |
|---|---|
| A square | 32 / 28. Where all tools wouldn't fit: 4 narrower, never lower |
| An arrow | 8 in a place 16 wide, always, also where the button and its arrow are one |
| Rows of tools | 2 down to a draft of 675, as in 1.3.0. Below that 3, and 1 in a low window |
| Between two rows | 4 |
| Between two columns | 8 at least, 4 where the tools stand closer, 12 as a rule, 24 at most. In a very wide window the rest stays before Link |
| Font box | 92 to 164 wide. It takes what the first column has to spare |
| Size box | Two squares wide |
| Attach | At least 56 wide, as tall as the rows, icon of 20 above the word |
| Above and below the band | 12 |

- **The One Axis Rule.** In a row of tools, every icon, letter and arrow is centred on one line. In a column, what each row has there begins on one line.
- A narrower window has a smaller plan and never a crooked one. The plans are written down in `ToolBand.cs`, from the largest to the smallest, and the first that fits is taken.
- The order is the one from before, with Attach large at the far right and Link, Picture, Signature and More before it (owner, 27 December 2026).
- Nothing goes into More while there is room, and the tools stand closer before the first one goes there (owner, 30 December 2026: two rows, as in 1.3.0).
- The tools leave the keyboard in the text, so pressing Bold doesn't take the caret away.
- A colour tool shows the colour it will use, as a bar of 14 × 3 that hangs under its sign. The sign itself stays on the line of its row. The highlighter and the A are a pair: one height, one width, one weight of line.

### Calendar

- The views are Day, Work week, Week, Month and Agenda, in one selector of 440. In a narrow window it is one button.
- Hours stand in a column of 64 at the left. Today has a filled square and its name in the accent. Hours outside work are slightly grey.
- Events are neutral greys. The grey says how busy the time is:

| Event | Ground |
|---|---|
| Busy | `Pick` |
| Free, tentative, draft or cancelled | `EventSoft`, fainter (#EAEAEA, #222120) |
| Out of office | `Chosen`, stronger |
| Invitation without an answer | Stripes |
| Chosen | `EventOn`, the strongest (#BDBDBD, #5A5959) |

- The title is 13 and semi-bold, and the place 12. A cancelled event is crossed out and says "Cancelled: ".
- No sign takes room from the title (owner, 26 December 2026). Only repeats, files, an online meeting, "private" and the answer Tentative have a small sign. Tentative has the plain question mark of its button, because a fainter grey alone is easy to overlook. It is as grey and as tall as the signs beside it, never in a colour and never in a circle (owner, 29 December 2026).
- An event whose changes wait on this PC says "Changes not sent: " before its title (owner, 29 December 2026).
- What you change shows at once at 55 percent of its strength, and goes back with a reason if the service refuses.

**An invitation above an email** is a grey card. It says who invites, when, where, and whether you are free, and then offers Accept, Tentative and Decline. Accept has a green tick, Tentative a brown question mark and Decline a red cross. The same three signs belong wherever an answer is shown.

### Windows and questions

- Every window has the program's own title bar with buttons of 46 at the right. Closing is red under the pointer.
- A question is 460 wide, on `Paper`, with 24 at the sides. The title is 16 and semi-bold, the text says what will happen, and the buttons stand at the bottom right.
- Its buttons are verbs that can be understood without the text: "Discard" and "Keep editing", not "Yes" and "No". "OK" is only for a message that asks nothing.
- Esc always means the harmless way out.
- A window of its own is only for something that needs a decision. Everything else is said where it happened.

### The line at the bottom and notices

- **The line at the bottom** says what just happened, in 12, for 9 seconds. A problem stays 20 seconds and is red. It can hold a word to press, such as "Undo".
- **Whatever can be undone offers Undo there.** It isn't asked about beforehand.
- **The card for a saved file** stands in the lower right corner of the pane, 16 from both edges and 316 wide, with corners of 15 (owner, 29 December 2026, from five designs).
  - It has the icon of the file, its whole name, "Saved in" with the folder, and two buttons of the same width: "Open", filled, and "Show in folder".
  - Its ground is `Card`: in dark themes exactly the grey of an attachment, in light ones a step stronger, because it lies on a white page.
  - It goes after 10 seconds. While the pointer or the keyboard is on it, all of them stay, and at least 3 seconds longer.
  - Several stand 8 apart with the newest at the bottom, and none covers another. In a low window the older ones take one line each.
  - It never takes the keyboard and moves nothing. F6 goes to it and Esc closes it.
- **A notice of new mail** is 380 wide, stands 16 from the corner of the screen, stays 8 seconds and shows three emails at most, then "And 4 more". It never takes the keyboard and never brings Correspo to the front.
- **A reminder** follows the same rule and stays until it is answered. A notice of mail stands 8 above it.
- During quiet hours, meetings that count as busy and full-screen programs there is no notice of mail, if the user wants that.

### Preferences

- The window is 960 × 760 and at least 560 × 440. The pages are at the left in a column of 248, which becomes a row of icons 60 wide in a narrow window.
- The pages in their order: Accounts, Appearance, Reading, Writing, Signatures, Notifications, Rules, Automatic replies, Keyboard, Storage, About.
- A page has a heading of 20, sections of 16 with a line and 24 of room above and below it, and rows as high as a field. It is never wider than 760.
- A row has its name and explanation at the left and its control at the right. Lists to choose from and selectors are all 240 wide.
- Every setting has a name that says what is so when it is on. Below it is one sentence, only where the name isn't enough.
- **Changes to the look show at once.** "Save changes" keeps them and "Cancel" takes them back.
- Every setting can be found with the search at the top, by other words too. A setting that is found is marked for 1.8 seconds.
- **A setting that does something by itself starts switched off** (owner, 29 December 2026, about the file with the settings).
- **Time format** in Appearance chooses between the 24-hour and the 12-hour clock. It begins with 24 hours, counts for the whole program and shows at once, also in windows that are open.

## Motion and scrolling

**The Short And Useful Rule.** Something moves only to show where it went or that work is being done. Nothing moves to be looked at.

| Movement | How long |
|---|---|
| The filled piece of a selector | 0.13 s, fast at first and slower at the end |
| A card for a saved file comes / goes | 0.2 s for its room, 0.16 s for the card / 0.12 s for the card, then the others sink into its place in 0.2 s |
| A scroll bar appears / goes | 0.1 s / 0.3 s, 1 s after the last movement |
| The picture while an email loads | Begins after 0.17 s and goes in 0.18 s |
| The picture while fetching mail | 1.35 s to 6 s, and ends with a click, a key or the wheel |
| The launch window | 0.11 s and 0.18 s |
| A step of the introduction | 0.42 s |
| A menu, a pop-up, a change of shade under the pointer | None. They are there at once |

- Everything stands still when "Animations" is off in Correspo or in Windows.
- **Scrolling** glides to where the wheel sends it, by whole pixels of the screen, one step for each picture, and every picture goes equally far while the finger does. A finger on a touchpad is followed more closely than a wheel. It ends at the end, without a bounce.
- The speed can be set from 0.2 to 3 times, and the gliding can be switched off by itself.
- While something moves, Correspo asks the screen for its highest rate, up to 120 pictures a second.
- **Scroll bars** lie over the content and are hidden at rest. They are 4 wide, 7 under the pointer, without a track or arrows. All of them are the same, also beside an email.
- There is one means for all of it, `Wheel.cs`. It goes by the time of the picture and not by the moment the touchpad reports.

## Words

Correspo speaks plainly and politely, like a good colleague who has little time.

**The Plain Words Rule.** Say what happened, then what to do. No technical words, no exclamation marks, no jokes, no "Oops", and no blame.

- **Spelling** is British: colour, organise, cancelled, centre.
- **Capitals** only at the beginning: "New mail", "Save changes", "Mark as read". Reply All is written as Outlook writes it. Names keep their capitals.
- **A button** is a verb, or a verb and its object: "Send", "Bring back", "Send cancellation".
- **A question** is a full sentence with a question mark: "Move the meeting?"
- **A result** is short: "Moved back", "Draft kept in Drafts", "Automatic replies saved".
- **A failure** says what and why, or the way on: "The draft could not be saved. Correspo keeps trying." "The clipboard is in use by another app. Try again."
- **Lists that are empty** say so in a sentence.
- **Missing things** stand in brackets: "(No subject)", "(Unknown sender)".
- **Names from the user** stand in curly quotation marks: “Harbour plan”.
- **You** is the user. **Correspo** is the program, and it never says "I" or "we". In Preferences the choices are spoken by the user: "When I move on to another message", "Ask me each time".
- Full stops after sentences, none after labels and buttons.

### Dates, times, numbers

- **The clock** is the 24-hour clock in the whole program, or the 12-hour clock if the user chooses it in Preferences. The choice changes what is shown and never what is stored or sent. A time is understood either way when it is typed. Typed without AM or PM, it stays in the half of the day that the field was in.
- **A full date** is "Tue 22 Dec 2026". The month is always a word, because 03/04 is two different days.
- **From and until** has a dash without spaces between two times, 14:00–14:45, and with spaces between two dates, 27 Dec 2026 – 2 Jan 2027.
- **Large numbers** are grouped, and one thing isn't many: "1 message", "2,140 messages".
- **Sizes of files** are "85.9 KB" or "2.4 MB".

The website, the page on GitHub and the Microsoft Store have a livelier voice of their own. It doesn't belong inside the program.

## Reaching everything

- Everything works with the keyboard. Tab goes from part to part, the arrows move inside a list or a group, Enter opens, and Esc goes back.
- The place of the keyboard is always visible while keys are used, and isn't shown after a click.
- Ctrl+Z works in every field and after moving, deleting and archiving. Ctrl+Enter sends. Ctrl+F finds in the open email, and Ctrl+Shift+F forwards. F9 gets new mail. Ctrl+comma opens Preferences. The page Keyboard in Preferences has them all.
- Alt+Left and Alt+Right go back and forward, and so do the back and forward buttons of a mouse and the browser keys of a keyboard. No other shortcut has Alt alone.
- Every control has a name for a screen reader. A row says in one sentence: whether it is unread, flagged, who wrote, the subject, the files and the date. Day headings are headings there too.
- News in the line at the bottom is read out politely and never interrupts.
- **The Never Colour Alone Rule.** Whatever a colour says is also said by a shape, a word or a sign. Unread has a bar and a dot, flagged has a flag, a failure has a sentence.
- Arabic, Hebrew and other languages from right to left run in their own direction, in rows, fields, subjects and emails.
- A target is at least 32 × 32 (28 in Compact). Two are smaller: the cross on a tab, at least 24 each way, and the narrow arrows beside the writing tools, 16 wide and 32 high.

## Foldera and Windows

| From Foldera | From Windows | Correspo's own |
|---|---|---|
| The greys and their strengths | The font and the icon font | Subjects as folders |
| Panes that change their shade | Round corners of a window, and its three buttons | Send as one tall piece |
| Folders, single rows, pieces with 10 corners | Check boxes, sliders and text fields, in Correspo's colours | The yellow row of a flagged email |
| Choosing and saving files, while its Quick Picker is on | Snapping windows, text size, right-to-left | Stripes for an unanswered invitation |
| Showing a file in its folder | The window for files, where Foldera isn't there | The purple double arrow, as Outlook users know it |

Correspo never needs Foldera and never changes it. If Foldera isn't there, Windows' own way works and a line says so. When the two programs differ for no reason, Foldera's way is the first one to look at.

## Do's and Don'ts

### Do:

- **Do** take every colour, size and distance from the tables above, by its name.
- **Do** let a grey say "pointed at", "pressed" and "chosen".
- **Do** use the accent for what is unread, what is on show and the one main button.
- **Do** say why something can't be used.
- **Do** offer Undo instead of asking beforehand.
- **Do** look at every new part in light, in Coal, in Compact, at 150 and 200 percent and in a narrow window.
- **Do** keep the names of files whole.

### Don't:

- **Don't** fold, collapse or hide mail, for any reason.
- **Don't** add a shadow, or an outline around a pane, a menu or a search field.
- **Don't** give another key with Alt a task.
- **Don't** wash out the accent, and don't put words in `AccentFill` on a page.
- **Don't** use yellow for anything but a flagged email.
- **Don't** make a button that deletes red before the pointer is on it.
- **Don't** move the list, the choice or the keyboard because something arrived.
- **Don't** use a letter, a keyboard sign or an emoji as an icon.
- **Don't** put a small label in capitals above a heading.
- **Don't** set smoothing, a third weight or a second font in the program's own windows.

## Adding a new part

Go through this before it is built, and once more before it is shown.

1. **Does it belong?** Hold it against the rules above all others. Say so if it drifts, whoever had the idea.
2. **Is there something already?** Look for a part in Correspo, then in Foldera, then for a good, light, free tool.
3. **Where would it be if it had always been there?** Not where there happens to be room.
4. **Does it use only the names above?** Colours from `Palette.cs`, sizes and distances from `UI.cs`, icons from `Icons.cs`. A new value goes there first, with its reason.
5. **Does it have all its states?** At rest, pointer, pressed, chosen, keyboard, switched off with a reason, waiting, failed, and empty.
6. **Does it stand in line?** Icons on one axis, words on one edge, distances from the grid. Measure it, don't guess.
7. **Does it follow the switches?** Compact, straight corners, outlines around panels, animations off, every main shade.
8. **Can it be reached and heard?** By keyboard alone, with a name for screen readers, with a tip.
9. **Are the words plain?** Read them aloud.
10. **What does it cost?** Memory and speed of typing before and after.
11. **Has it been seen for real?** Look at a picture of it with practice mail, and then at the owner's own mailbox, where the odd things show.
12. **Is there a check for it, and is this document still true?**

## What checks which rule

The names are those of the areas in the test program. What no check looks at stands below.

| Rule | Area |
|---|---|
| Words are readable in every combination of colours | Preferences |
| Fills are exact, rings and marks can be found, greys are neutral | Foundations |
| One font, no font named elsewhere, Windows' smoothing | Foundations |
| Icons have a name and exist in the font | Foundations |
| Icon buttons of 32, icons of 16, ring of 2 | Foundations |
| Scroll bars of 4 that hide after a second | Foundations |
| Alt does nothing, except back and forward | Foundations, Window |
| Questions are whole at 200 percent | Foundations |
| Menus without outline in the theme's colour, readable, with ticks | Theme and menus, Foundations |
| Red only under the pointer | Theme and menus |
| Panes without outline, ring only after a key | Panes and fields |
| Rows, circles, unread, flagged and the three looks of the open email | Message rows |
| Day headings | Today, yesterday, older |
| Heights of bars and rows, in Compact too | Window, Command bar, Sidebar |
| Room for every pane at 150 and 200 percent | Window, Command bar 150, Command bar 200 |
| Every control has a name | Keyboard and names |
| Events, stripes, invitations and answers | Calendar, Calendar details, Calendar invitations, Calendar people |
| The writing window in every width and height | Composer, Composer in every size, Composer under review |
| The tools stand in line, at 24 widths and in both densities | Composer in every size |
| Names of files whole, and all files in sight | Save all |
| The card for a saved file | Saved cards |
| Emails readable in a dark theme | Reader in the dark |
| Even scrolling, one step for each picture | Scrolling, Frames on screen, Wheel everywhere |
| Notices never take the keyboard, quiet hours | Notifications and mail app |
| Every setting can be found and is whole at 200 percent | Preferences |

**What nobody checks yet:**

- that the distances come from the grid
- that no file outside `Palette.cs` names a colour, although `ARCHITECTURE.md` promises it
- that sizes of words come from the five
- that a time looks the same in every window
- that the words are British, without exclamation marks, and capitals only at the beginning
- that a ring can be seen on the stronger greys
- that the words on a chosen event can be read, when it is cancelled or a draft

## Where the program doesn't keep its own rules yet

Found while this was written, in version 1.3.0. What the next version has repaired since is no longer in the list. It was found in the code and in pictures from the checks. "Clear" means that anybody sees it, "slight" that one has to know, and "hidden" that it only matters to whoever builds.

| Where | The rule | What it does instead | Seen |
|---|---|---|---|
| Finding a word in an email | Search fields have no outline | A white field of 268 × 30 with an outline of 1.5 | Clear |
| The list in the window for reminders, and the sample "While an email loads" in Preferences | No outline | Both lie in a box with a thin outline | Slight |
| Dates in the date fields | The month is a word | Windows' short date, such as 12/29/2026 | Clear |
| The same ring in dark themes | 3 to 1 | In Coal it has 2.95 on the grey for the pointer and 2.49 on the grey for chosen things | Slight |
| A cancelled event or a draft in the calendar, once it is chosen | Words have 4.5 to 1 | Its title stays in the quiet grey while the ground gets stronger: 3.9 in Light and 3.4 in Coal | Slight |
| A few words | British spelling, and verbs on buttons | "Minimize", "Maximize" and "Capitalize Each Word", as Windows and Office write them, and one question that is answered with "Yes" and "No" (Ctrl+Enter) | Slight |
| Filled buttons on a dark page | Easy to find | The words on them are easy to read. The button itself has only 2.4 to 1 against Coal, and 1.3 to 1 for Cobalt on Steel. That is the price of showing the accent exactly | Slight |
| Things that are switched off | 38 percent | Words in a menu have Windows' own grey | Slight |
| Words of 11, 10 and 9 | The five sizes | The size of a file, the badge of an account, the small 2 of x² | Slight |
| Distances of 5, 6, 7, 9 and 18 | The grid | In menus, attachments, writing tools, events and the invitation card, whose margin is written into it by hand | Hidden |
| Suggestions | 4 below a field | Some lists open 5 below | Hidden |
| Colours written into single files | Colours only in `Palette.cs` | People, categories and files in `Rows.cs` and `Icons.cs`, the circle on the taskbar, the strip of accounts, the envelope, the launch window, the text colours for writing | Hidden |
| A very narrow email | Nothing important disappears | Reply All and Forward move into More. The first design said that none is ever hidden | Slight |
| New mail on the taskbar | One circle in red | With the red one switched off, an orange one appears for new mail. It is explained in Preferences and nowhere else | Slight |

## Questions that were settled

The four questions of version 1.3.0 were answered by the owner on 29 December 2026:

1. **Fields for dates and times lose their outline:** yes.
2. **"Draft" stays red:** yes, written down as an exception under The Red On Approach Rule.
3. **A lighter blue for Send on a dark page:** no, the accent stays exactly as it was picked.
4. **One look for the keyboard's place:** yes, as suggested.
