# 0116. One dropdown for every list of choices, and a native select's list drawn in the page

**Status:** Implemented. Keeps [0084](0084-the-readers-controls-in-the-hero-everything-else-in-tabs.md)'s
native select for the list, and draws its list in [0075](0075-the-editorial-redesign.md)'s shapes.

## Context

The owner found the game page's list menu looking broken when open: the chevron beside "+ Backlog" opened a
box narrower than the button, its four names in unpadded rows, with no mark of hover or of the current list,
hanging over the line below. It was not a regression. The chevron is a native `<select>` 36px wide
(0084 §2), and Chrome on Windows draws a select's list itself, outside the page: as wide as the select or
its longest option, with its own row padding and the system's highlight. CSS reaches only the options'
colours and font there. The trial site and master computed the same styles; every class reached the build.

Looking for the rest found fifteen places that open a list of choices, built four ways and sharing nothing:

- **Fourteen native selects**: the list picker's two (0084), the browse page's six filters (0032), the
  lists page's sort, the playthrough and review forms' four, the import review's two, and the admin page's
  three. Each opened the system's list.
- **Two checkbox panels**, the lists page's platform and tag filters, one a copy of the other in classes of
  its own, drawn in the page's colour rather than a surface, with rows about 30px tall. The platform panel had
  no Escape and always opened from its button's left edge, so on a phone, with the button wrapped to the
  right, it ran off the screen.
- **One menu**, the account menu, the best looking of all and the only one with `role="menu"`, which promises
  a menu's keys, but focus stayed on its button, the arrows did nothing and Escape did not close it.
- **Two comboboxes**, the search's suggestions and the tag field's, each with its own rows.

Four panel colours, row heights from about 22 to 40px, and three ways of marking the pointer's row.

## Decision

### 1. One panel and one row, written once

`index.css` holds them as utilities beside `btn-primary` and `rule-heavy` (0075): `menu-panel` and
`menu-item`, with `menu-item-danger`, `menu-divider`, `menu-heading` and `menu-highlight` for their parts.

- The panel floats, so it is a surface (`bg-surface`) with the floating panel's edge (`line-strong`), the
  `--radius-lg` corner and a shadow, `--menu-shadow`, which the search's panel takes too. It is at least
  12rem wide, or its trigger's width where that is wider, and never wider than 20rem or the screen less its
  gutters; past 20rem tall, or the screen, its rows scroll inside it.
- A row is 36px tall with a mouse and 44px wherever the pointer is a finger (`pointer: coarse`), in the body
  type at 14px, 16px on touch, in `fg-soft`.
- The pointer's row is raised. The keyboard's is `menu-highlight`: the primary's tint with a bar of it at
  the row's start and a transparent outline that a forced-colours theme draws, which is what the search
  marked its highlighted game with before. The two never look alike, so a row under a resting pointer is
  never taken for the one Enter will choose. A combobox, whose keyboard place the pointer moves too, gives
  that place the highlight.
- The current choice is a tick in the primary in a slot every row keeps, and stronger words. A row that undoes
  or leaves ("Take out of …", "Sign Out") is in an error's words under a hairline.

Every value is an existing token, so every palette (0082) draws it, and nothing was added to `theme.css`.

### 2. Two shapes, one family

- **Choosing one value is a native select**, given `select-menu`. Where the browser supports
  `appearance: base-select` (in November 2026, by caniuse: Chrome and Edge from 135, Safari from 27 on macOS
  and iOS, Samsung Internet from 29, about 79% of browsers), it draws the select's list in the page, and the
  utility gives that list the panel and the rows. The select keeps whatever look its place gives it. A
  select inside a larger control names the control with `--menu-anchor` and its list hangs from all of it,
  as the list picker's hangs from "+ Backlog" and its chevron together. The list opens under its control
  when it fits there (`position-try-order: normal`: the browser's own order is whichever side has more room,
  which opened lists over the page's title from controls below the middle) and turns up or over when not.
- **A menu of actions, or a set of checkboxes, is ours**, on the same utilities: the account menu, the two
  filters, the tag field's suggestions. The account menu now behaves as its role says: focus goes to its
  first item as it opens, the arrows go round and Home and End jump (`@/lib/menuKeys`), Escape hands focus
  back to its button, and Tab leaves it closed, its items being out of the tab order. The handle over it
  names it rather than sitting inside it as a child a menu may not hold. Both filters close on Escape and
  open from their button's end where its start is too near a narrow screen's right edge
  (`@/lib/menuPlacement`, which the tag filter had alone).

### 3. Native selects are drawn, not replaced

The alternative was a picker of our own, a button and a listbox in a popover, in place of the selects in the
hero and the toolbars. It would look the same in every browser, Firefox included. It was turned down: it is
type-ahead, scrolling, flipping, focus and ARIA rebuilt by hand, each a place to get wrong; it puts script
into the hero, which has to draw the same on the server, signed out and signed in (0084 §1); and the smoke
test and a dozen tests would change with it. A select drawn in the page keeps the keyboard, type-ahead, the
screen reader's reading, the form's value and the smoke test's `selectOption`, for a class and some CSS.

### 4. On a phone, ours too

Where a phone's browser draws a select in the page it draws ours, with thumb-sized rows, the tick and the way
out set apart, rather than the system's wheel or sheet, so the list beside the lists page's filters looks like
them. The owner chose this over keeping the system's picker on phones.

## Consequences

- **Firefox, and browsers before those versions, keep the system's list**, as every reader had before. The
  CSS sits under `@supports (appearance: base-select)`, so they see no change at all. Nothing of ours reaches
  their list but the options' colours.
- **A select drawn in the page is as wide as its chosen option**, not its longest, as a native one is. The
  list picker's select of a game in a list is therefore at least 12rem, the menu's own width, so the hero's
  row does not move when the game changes list; its height is the same 40px. The browse filters and the
  lists sort are narrower than before and follow their choice.
- **A select drawn so is laid out as a box**, inline-flex, so one that sits alone on a line, as the list
  picker's do, is given `flex`, or it rides the line's baseline below the button beside it.
- The game cards' list overlay is not a dropdown and is left as it is; making it one is a decision of its own.
- A new dropdown is `menu-panel` and `menu-item`, or a select with `select-menu`, and nothing else
  (`.claude/rules/frontend.md`).
