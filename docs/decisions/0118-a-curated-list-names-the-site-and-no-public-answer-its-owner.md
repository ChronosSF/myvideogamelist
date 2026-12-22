# 0118. A curated list names the site, and no public answer names its owner

**Status:** Implemented (the second of [`specs/custom-lists.md`](../../specs/custom-lists.md)'s three steps). Builds on
[0117](0117-a-custom-list-is-its-owners-private-until-published-at-an-address-of-its-own.md) (the lists),
[0042](0042-admins-are-named-in-configuration.md) (what an admin page may write), [0058](0058-a-withdrawal-leaves-the-edge-when-it-is-made.md) (withdrawal) and
[0035](0035-a-local-copy-of-what-igdb-said.md) (the game cache).

## Context

The feature opens with lists already in it, and the owner wants them prepared by an agent and pasted in
whole. The spec's §13, amended on 2026-12-22, says what they are: rows in the same tables under the admin's
account, marked `IsCurated`, carrying "Curated by MyVideoGameList" where a member's list names its owner. This
record keeps what the build had to work out.

## Decision

### 1. One predicate with the exception in it, and one narrowing of it

`PublicProfileContent.PublishedLists` asks for the profile's gate *or* the mark, so every public read has the
exception without knowing of it. What is about an owner reads `ProfileLists`, the same query less the curated:
a profile's lists, its count, whether it is listed, and what can be reported. It is a `Where` on the first and
never a predicate of its own.

### 2. The owner is null, and the null is the whole mark

`PublicCustomListDto.Owner` is null for a curated list, decided in the query, so the owner is never read. There
is no `isCurated` beside it on the public answer: two facts that must agree can disagree, and the client draws
the site's name exactly where there is no owner to draw. The admin finds the page's Edit link by holding the
list among their own, which the browser already knows, and not by anything the page says.

A report is refused as the 404 every unseen list gets, even under its owner's public id. Any other answer would
let somebody ask whether a given account is the one the site's lists sit under.

### 3. A private profile can have something at the edge

Until now an account with a private profile had nothing at the edge to take back, and the code relied on it.
With a curated list it can, so:

- **A curated list's own events** send its page's path whatever the profile is, and never the profile's,
  which does not show it.
- **The account's deletion** sends the path of every list anybody could see, asked with the public predicate
  before the delete, for a private profile too.
- **The owner's other events** leave curated lists out, because their pages show nothing that changed.

### 4. The block is read by a pure class, and every problem is named at once

`CuratedListBlock` reads the text and never stops at a problem. A line that is wrong in one way is still read
for the rest, so an id under a note that is too long is still looked up. The limits are asked of
`CustomListPolicy`. A line's number counts every line of the paste, the empty and the `#` ones included, as a
text box counts them.

`ranked:` is required although it has an obvious default: whether a list is an order is the first thing a
reader sees about it, and a block that forgot to say is worth one more paste.

The answer is the usual 400, with every sentence under `block`. It is built by hand, because a `ModelState`
stops taking errors at two hundred and a list may hold 250 games.

### 5. An id IGDB did not answer for is not called wrong

`IGameCacheService` never says that IGDB failed: a game it could not ask about is absent from its answer
exactly as one that does not exist is. For a page that is right. Here it would tell the admin that every id in a
good block is wrong. The row says which it was, since IGDB having no such game leaves a tombstone and a failure
leaves nothing, so an id with no tombstone is reported as not checked. Either way nothing is made.

### 6. Every game is given its position

The games all join at one moment, and an unplaced game queues by when it joined and then by its id, so a block
stored without positions would be shown in the order of its ids. They are stored a `HandOrder.Step` apart, as
the client hands them out.

### 7. Only an admin of today writes one, and an admin takes one down unasked

The mark is a fact about the list, and the account under it need not stay an admin: `Admin:AccountIds` is
one parameter, and pointing it at another account changes who the admin is. With the mark never cleared, a
report refused and a hide needing a report, the old account would have gone on writing under the site's name
with nothing in the application to stop it. So the standing that is not asked for reading is asked twice more:

- **Writing asks for the policy's own answer as well as ownership**, `AdminAccounts`, in `CustomListService`
  beside the queries that find the list, at every write. Two are not asked, making it private and deleting it,
  because a withdrawal is never refused (0081). The save that makes one private takes the visibility and leaves
  the words as they are stored, so that words a stale tab sent with it cannot stand in its way.
- **An admin hides a curated list with no report.** The report is what keeps an admin off a member's words until
  a reader asks (0076 §3); these are the site's words, and nobody can report them. The hide is the moderation
  card's own, sent to the edge at once, and the Curated lists card is where it is pressed, over every curated
  list whichever account it is under. A member's list with no report is still not hidden.

The refusal is a 403 with a sentence, where another account's list is a 404. The 404 hides whether a list
exists, and its owner knows this one does; the sentence is for the editor, which would otherwise have to guess.
It is also the one status for which `moveInHandOrder` shows what the server said in place of "try again".

Rejected: clearing the mark when its holder stops being an admin. The list would become a member's list under
the old admin's handle, publishing as theirs what was written as the site's, or vanish behind their private
profile, on a configuration change that no request sees happen. Rejected too: moving the lists to the new admin,
which is a write to rows no request asked for, and leaves two admins at once with no answer.

## Consequences

- **Step three's surfaces must take a list with no owner.** The browser, the home section and the game page's
  section draw `PublishedLists`, so curated lists are in them. Each has to answer a null owner for one, and
  "one a member among the newest" cannot be counted by an account whose lists are the site's.
- `IsCurated` is set at creation by `CreateCuratedAsync` alone and cleared by nothing. A list made as a
  member's cannot become the site's, nor the reverse; the way across is a new list.
- **A new write to a list must ask `NotTheirsToWrite`**, as every one in `CustomListService` does. Step three's
  likes are the liker's rows and not the list's, so they do not.
- A curated list whose holder is no longer an admin is written by nobody: its holder is refused and the new
  admin does not own it. To change one, name the account again or hide it and make another.
- The mark is in the owner's own answers and in their export, since it is theirs to know.
- An answer lost on its way back leaves the admin unsure whether the list was made. The card says to look before
  pasting again, since a block is a new list every time.
- The format is stated in the spec and in the card's placeholder. The parser is the authority.
