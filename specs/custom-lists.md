# Spec — Custom lists

Status: **step one built** (§16; ADR [0117](../docs/decisions/0117-a-custom-list-is-its-owners-private-until-published-at-an-address-of-its-own.md));
steps two and three proposed. The shape was agreed on 2026-12-07.
Relates to: ADR [0010](../docs/decisions/0010-monetization-model.md) (the free cap), ADR
[0018](../docs/decisions/0018-append-only-status-event-log.md) (a list is not a status), ADR
[0024](../docs/decisions/0024-the-ownership-contract.md) (the ownership contract), ADR
[0027](../docs/decisions/0027-usernames-and-public-profiles.md) §6 and ADR
[0028](../docs/decisions/0028-a-games-community-view.md) (the gates, the cursor, what is fetched
after hydration), ADR [0058](../docs/decisions/0058-a-withdrawal-leaves-the-edge-when-it-is-made.md)
and [0081](../docs/decisions/0081-a-withdrawal-is-never-refused-and-one-accounts-are-paced.md)
(withdrawal), ADR [0076](../docs/decisions/0076-a-reader-reports-and-an-admin-withdraws.md)
(moderation), ADR
[0096](../docs/decisions/0096-a-profile-is-addressed-by-a-public-id-with-its-username-after-it.md)
(addresses), and [`docs/data-model-plan.md`](../docs/data-model-plan.md). #134 is the lists, #204
the browser, and the lists half of #206 is §10.2 here.

---

## 1. What this is

A member makes a list of games of their own: "Co-op games worth finishing together". It has a
name, a description, an order, and optionally a sentence beside each game. Its owner can publish it,
and a published list has a page of its own, can be liked, and can be found without knowing who made
it: in a browser of members' lists, on the home page, and on the page of every game it holds.

It is a different relation from the five statuses, as the data-model plan already says: a game is in
exactly one status and in any number of lists, adding one has no *from*, and nothing about a list is
a statistic. So it writes no `UserGameEvents`, and a game on a list needs no entry in its owner's
library: "games everyone should play" may hold games its author never logged.

## 2. What was decided on 2026-12-07

| | Decision |
|---|---|
| The word | They are **lists**. Where they sit beside the five statuses they are "your own lists". "Collection" already means a library on the import page |
| The cap | **Three** lists an account, as 0010 has it, from the first day: a cap can be raised any day, and lowering one takes lists away. An admin has none (§13) |
| Notes | Each game may carry a short note, plain text |
| Likes | One per member per list, counted and never listed, and not on one's own |
| The owner's history | Adding to a list is **not** in `/api/user/history`. That history is about playing |
| A browser | Members' lists are found on a page of their own, not only through their owners (§10.1) |
| The home page | A section of members' lists, newest first, with the admin's picks ahead (§10.2) |
| The game page | A game's page names the lists it is on, most liked first (§10.3) |
| Curated lists | The admin seeds the feature with lists of their own, made from pasted lines on the admin page (§13) |
| The address | A published list has a short address of its own, `/list/{listId}/{name}`, not one under its owner's profile (§7, §11) |

## 3. The data

Three user-owned tables and one of reference data. The names are the data-model plan's; the columns
are amended here, and the plan is amended with the build.

| Table | Columns | Notes |
|---|---|---|
| `CustomLists` | `Id`, `UserId`, `PublicId`, `Name`, `Description`, `Visibility`, `IsRanked`, `CreatedAt`, `UpdatedAt`, `PublishedAt`, `HiddenAt` | `PublicId` replaces the plan's `Slug` (§7). `Visibility` is `private` or `public`, default `private`, check-constrained as `Reviews.Visibility` is. An alternate key on `(Id, UserId)` for the items' foreign key |
| `CustomListItems` | `CustomListId`, `UserId`, `GameId`, `Position`, `Note`, `AddedAt` | Key `(CustomListId, GameId)`: a game is on a list once. Carries its own `UserId` and reaches its list by `(CustomListId, UserId)`, as every child of a user-owned row does (0024, 0025). An index on `GameId`, for §10.3 |
| `CustomListLikes` | `UserId`, `CustomListId`, `CreatedAt` | The **liker's** row, as a report is the reporter's: it cascades from the liker's account and from the list |
| `FeaturedLists` | `CustomListId`, `FeaturedAt` | Reference data, as `ComingSoonPicks` is: no `UserId`, written only by the admin page, cascading from the list |

`GameId` is an IGDB id with no foreign key, as everywhere (0035), and a list renders its games
through `IGameCacheService`, so a list survives an IGDB outage.

## 4. What a list holds

- **Name:** required, at most 80 characters. Normalised and checked as `TagNamePolicy` does it: NFC,
  whitespace collapsed, control and format characters refused. That is the stricter of the existing
  policies, and it keeps #348's invisible characters out from the start. Names need not be unique:
  a list is addressed by its id.
- **Description:** optional, at most 500 characters, plain text with its line breaks kept, as
  `BioPolicy` has a bio. Unlike a bio it also refuses invisible formatting characters, as a name and a
  note do: it is shown beside a member's name on a page made to be shared (ADR 0117 §6).
- **Note on a game:** optional, at most 280 characters, one line, the same refusals.
- **Games:** at most 250 a list.
- **Lists:** at most three an account. The count is of rows in `CustomLists`, private ones included.

Every word is rendered as a text node, never as markup. The limits live in one server policy,
`CustomListPolicy`, and are restated on the client in `@/types/customList` under
`serverMirrors.test.ts`, as the community floors are. A name's and a note's rules are `OneLineText`, which
`TagNamePolicy` now delegates to, so the two cannot drift.

## 5. Order and rank

Every list has a hand order, whether or not it is ranked. `CustomListItems` is the third
`IHandOrdered` table: the same sparse `Position`, written through `HandOrderStore`, with
`CK_CustomListItems_Position_Range` and a place in `HandOrderTests`' inventory (0054, 0064). A game
just added has no position and queues after the placed ones by `AddedAt`, as an unplaced backlog
game does.

`IsRanked` decides one thing: whether the page draws numbers. A ranked list is the same order with
"1, 2, 3" beside it.

On the client the editor uses `useReorder` and `ReorderHandle` unchanged, and its moves are a third
caller of `moveInHandOrder`.

## 6. Who can see a list

A list is **private by default**. A published list names its owner, so two gates apply and the
narrower wins, exactly as for a review (0027 §6, 0028 §2), with moderation's as the third (0076):

> a list is shown to anybody but its owner only when it is `public`, **and** its owner's profile is
> public, **and** it is not hidden.

The test is one predicate in one place, beside `PublicProfileContent.PublishedReviews`, and every
public read draws it in the query, never as a filter on the result. A private list, a hidden one, an
id nobody holds and a malformed id are the same 404.

Profiles are private by default too, so most members who publish a list will have a profile nobody
can see. The visibility switch therefore says so where it is set — "Nobody can see this until your
profile is public" — and offers the change. That sentence is the difference between a feature that
works and a shared link that answers 404.

`PublishedAt` is stamped the first time a list is made public and never again. It is what "newest"
means everywhere in §10, and it is immutable so that a cursor can be built on it (0028 §7): making a
list private and public again does not move it to the front. A public list always has it, which
`CK_CustomLists_Published` holds.

## 7. Addresses and pages

A list is addressed by a `PublicId`: twelve characters from `PublicIdPolicy`'s alphabet, drawn the
same way as a profile's. The row's own `Id` never leaves the server, the admin's acts included. The name
in an address is for people and is never looked up: any other spelling, or none, is redirected to the
current one, kept by nobody, as the profile's is (0096). The list's part is made on the client
(`listSlug`): lower case, accents off, every run of anything that is not a letter or a digit one hyphen,
letters of every script kept, at most sixty characters; a name with no letter or digit has none, and the
address ends at the id.

| Address | What | Rendered | Cache |
|---|---|---|---|
| `/lists/own` | The owner's lists, and "New list" | In the browser, signed in | `private, no-store`, `noindex` |
| `/lists/own/{listId}` | The owner's editor for one list | In the browser, signed in | `private, no-store`, `noindex` |
| `/list/{listId}/{name}` | The published list, for everybody | On the server, anonymously | `CACHE_PROFILE` |
| `/lists/community` | The browser of members' lists (§10.1) | On the server, anonymously | Not kept at the edge |

**Two pages, as a profile is two pages.** The public page's loader sends no cookie, because the
render is the same for every reader and is kept at the edge. So it cannot be the owner's editor, and
a private list has no page there at all. The owner edits at `/lists/own/…`, and the public page
shows its owner an "Edit" link after hydration.

**The published page has a short address of its own**, decided on 2026-12-07 over the alternative
of nesting it under its owner's `/u/{publicId}/…`: it is the link people share, and one id reads
better than two. The price is in §11. Every withdrawal a profile already makes invalidates
`/u/{publicId}*` (0058), and a list at its own address is not under that prefix, so it has to be
named in each of them.

`/list/…` and `/lists…` differ by a letter, and the edge tells them apart: `/lists*` is passed
through uncached, and `/list/…` is not under that pattern, so a published page is kept like any
other. The pattern must stay as it is.

**The owner's pages and the browser sit under `/lists`**, which the edge already passes through
uncached with every query string (`Edge.cs`). That matters twice: the navigation bar has no room
for a seventh link at 768 pixels, and the pages cache policy has room for one more query-string name.
`/lists` becomes three tabs, as the game page and the profile are two (0084): the five statuses, your
own lists, and members' lists. Step one built the first two, "By status" and "Your own", the working
labels (§17); the page keeps its title, "My Lists", until members' lists join it.

Signed out, `/lists` shows its sign-in prompt as today, with the tabs above it, so members' lists are
one press away. The navigation's "Lists" link has had nothing to show a visitor until now.

## 8. Putting games on a list

- **In the editor:** a search box that adds what is chosen. `useGameSearch` is the hook and
  `ImportRowSearch` was the existing picker built on it; the editor's is that picker, generalised and
  renamed `GameSearchPicker`, not a third one. In the editor it stays open after a choice, so a list
  fills one game after another, and a game already on the list is drawn chosen.
- **On the game page:** a "Lists" control in the hero's `GameTrackingRow`, opening a panel of the
  reader's lists as checkbox rows with "New list" under them. The panel is `menu-panel` with
  `menu-item` rows (0116). The row must stay the same height server-rendered, signed out and signed
  in (0084 §1), and on a phone the control joins the first line beside the heart and the rosette. The
  hero clips what overflows it, so the panel is drawn `fixed` from the button as it opens and closes on a
  scroll, as a native select's list does. Its name never says "your list", which is the list picker's
  beside it: "Put on a list of your own".

The reader's lists are account-scoped client state, so they are held as `ListsProvider` holds its
own: the account in reducer state, completions stamped with it, the pending set in the reducer.

## 9. Likes

A signed-in member likes a public list once and can take it back. Nobody sees who liked a list, only
how many. An owner cannot like their own; a visitor's press opens the sign-in dialog.

The public page is anonymous and cached, so the count on it is the render's, and whether *this*
reader has liked the list is fetched after hydration. A like writes no withdrawal and invalidates
nothing: the count on the cached page follows within its five minutes.

## 10. Finding a list

Everything here shows other members' words beside their names, so everything here draws §6's
predicate. The three discovery surfaces add one bar: **a list appears only once it holds five
games**, so a public list of one game competes with nobody. A list's own page and its owner's
profile have no such bar.

### 10.1 The browser, `/lists/community`

- **Orders:** *Newest*, by `PublishedAt` then the list's id, paged by an encrypted cursor as the
  game page's reviews are (`ReviewCursor` is the model). *Most liked* is the top hundred and has no
  further page: a count changes while somebody reads, and a cursor is built only on keys that never
  change (0028 §7).
- **Search:** over names and descriptions.
- **By game:** `?game={id}` narrows it to the lists that hold one game. It is where §10.3's "all
  lists with this game" leads.
- **Further pages** come by a "Show more" button, fetched in the browser.
- **Search engines:** the plain address is indexable; an ordered, searched or narrowed one is
  `noindex, follow`, as a browse variant is (0032 §3).

The page is not kept at the edge, so it is rendered from its loader and a withdrawn list is gone
from the next request.

### 10.2 The home page

A section, "Lists from members", after Just out, in the part of the page both readers share. Six
cards: the admin's featured lists first (§13), then the newest, one a member among those.

It is fetched after hydration from an endpoint of its own that sends `no-store`, without the sign-in
cookie, and is not part of `/api/home`: the home page is kept at the edge and `/api/home` in memory
for fifteen minutes, and a withdrawal has to take effect when it is made (0028 §4, as #206 already
decided for a feed). It draws a skeleton in the cards' boxes, and with no list to show the section is
not drawn.

### 10.3 The game page

A section on the Overview tab, "On members' lists", directly after the member scores and reviews:
up to three lists that hold the game, most liked first and then newest, each with the game's place
where the list is ranked ("2 of 12"), and a link to all of them in the browser when there are more.

It is a third read beside the two the community section makes, fetched after hydration and never in
the loader, for the reason the reviews are: the game page is kept for an hour and servable stale for
a day. It keeps one body height in every state, as that section does, so its arrival moves nothing.

### 10.4 The profile

A public profile lists its owner's published lists, newest first, read by the profile's loader as
the favourites are. `PublicProfileContent.ListedProfiles` counts a published list that holds a game,
so a profile whose only public content is a list is in the sitemap and is not `noindex`: a public
figure counts what the page shows (#346).

## 11. Withdrawal and the cache

The published page is kept at the edge as a profile is, so what leaves a list has to leave the edge.
It is not under its owner's `/u/{publicId}` (§7), so no path a profile sends today reaches it, and
four things have to name it. Each is sent after its commit, and none can fail the write.

**The list's own events** send `/list/{listId}*`, and its owner's profile's own path, `/u/{publicId}*`,
beside it, since the profile's lists section (§10.4) shows the list's name, description and first covers
for as long as the profile is kept:

| Event | Sent |
|---|---|
| The owner makes it private, deletes it, takes a game off it, or changes its name, description or a note | Paced, as a review's withdrawal is (0081) |
| An admin hides it | At once |

Adding a game is not a withdrawal and sends nothing, nor does a new order, nor a description or a note
written where there was none: only what the page has shown can be taken back. "Has published" is a
list that is public and not hidden now: one made private or hidden sent its own path when it was.

**The owner's events** send the path of every list the account has published, beside the profile's
own: the profile made private, the account renamed, the account deleted, and a change or an admin's
clearing of whatever of the owner's the page shows beside the handle, the display name and the picture; a
bio, which the page does not show, sends the profile's path alone. The page names its owner, so
it is stale the moment any of those is. That is one path a published list, where the profile's own
path would have covered them all; with a cap of three it is at most three more, and each counts
against the invalidator's daily limit. The admin's account has no cap, and its events are rare.

**The sweep at a task's start**, which sends `/u/*`, sends `/list/*` with it, and the list files beside
the profile files: an owner's at-once event can be waiting in the queue of a task that died, as the
profile files' reason for being there already says (four paths a start; ADR 0117 §4).

**The sitemap's list files**, `/sitemaps/lists-*`, go with the owner's three at-once events, as the
profile files do. After a single list's withdrawal its file may name the page for as long as the
file is kept, which costs a crawler one 404.

The browser, the home section and the game page's section hold no copy anywhere, by §10.

## 12. Reports and moderation

A published list's page carries the Report button. A report of a list is a third subject on
`ContentReports`, beside a review and a profile:

- a nullable pointer to the list, cascading, and a third filtered unique index, so a reader reports
  a list once;
- `CK_ContentReports_OneSubject` rewritten to say "exactly one of three", which its `<>` cannot;
- the list in `POST /api/reports`' body, in the moderation queue, and in the reporter's export.

An admin **hides** a reported list (`HiddenAt`), shows it again, or dismisses its reports, each by the
list's public id. The moderation card shows a reported list's name, description and every note. A first
hide needs an open report, as a review's does. A hidden list is §6's third gate: gone from its page
and from every surface in §10, and still its owner's to edit or delete. An admin never changes a
member's words (0076).

## 13. Curated lists

The feature opens with lists already in it. They are **ordinary lists that the admin's account
owns**: the same tables, the same page, the same gates, the admin's handle on them, and the admin's
profile public for them to show. There is no second kind of list.

Making one by hand is thirty searches, so the admin page gains a card:

- **A list from lines.** A name, a description, whether it is ranked, and a box of lines, one game
  each: an IGDB id, and optionally a note after it. Every id is looked up through
  `IGameCacheService`; a line whose game cannot be found is named back by its number and nothing is
  created. Otherwise the list is created **private**, under the admin's own account, in the lines'
  order, and the card links to its editor. The admin reads it there and publishes it as any member
  would.
- **Featured.** The admin names lists to lead the home section, their own or any member's, by a
  list's address. A featured list still has to pass §6: one its owner withdraws is simply not shown.

This keeps 0042's rule. The card writes the admin's own lists and a table of reference data, and no
other member's row.

An admin's account has no cap. That is one function in the lists' policy, as `LookPolicy.CanChoose`
is for looks, and a paywall later replaces it and nothing else.

## 14. Ownership

- **The contract (0024):** the three user-owned tables are registered in `UserDataExporter.Manifest`
  and cascade from `AspNetUsers`; `UserOwnedDataTests` and the integration suite's
  `OwnershipCascadeTests` fail until they are.
- **The export** carries a member's lists with their games, notes and order, and the lists they
  liked by public id. It stays free. Step one exports two sections, `customLists` by the list's public
  id and `customListItems` naming it, positions as stored; a report of a list names it while a reader may
  still see it.
- **The import does not read lists back.** `ExportRoundTripTests` names them among what stays
  behind.
- **Start over keeps them.** All three tables are `Kept` in `LibraryResetService`: Start over
  empties the record of what was played, and a list is something its owner published, with no entry
  under it.
- **Deleting the account** takes the lists, their games and the likes the account gave, and the
  likes others gave those lists.

## 15. Search engines and sharing

- The published page returns `pageMeta(...)` with a path built from the loader's data, and is
  `noindex` when the API says it holds no game.
- The sitemap gains `lists-N.xml`: every list that passes §6 and holds a game. No IGDB call.
- A "Copy link" control on the page. The site has none yet.
- It shares the default image. A rendered card for a list is #139.

## 16. The order of the build

1. **The lists.** The tables, the policy, the owner's pages, the published page, the profile's
   section, withdrawal, the sitemap, the export, reports and hiding.
2. **Curated lists.** The admin's card for a list from lines, and no cap for an admin.
3. **Likes and discovery.** Likes, the browser, the home section with the featured picks, and the
   game page's section.

The first and third reach players and carry the `changelog` label; the second is the admin's alone.
The reasons that outlive the build go into a decision record with the first.

## 17. Open

- **The three tabs' labels** on `/lists`. "By status", "Your own" and "From members" are the
  working ones; step one uses the first two.
- **Whose handle the curated lists carry.** The admin's own account, or an account made for the
  site. Deployed, the admin is one id in one parameter, so a site account that is not the admin
  would have the cap and no card.
- **The home section before there is a moderation rhythm.** Featured and newest from the first day,
  or featured only until then.
- **Whether adding a game checks the id.** The wishlist and the favourites do not, and skip an id
  IGDB does not know when they render. The admin's lines must, since they are typed. Step one took the
  working answer: a member's add does not check it.
- **Later, and not in this build:** `friends` as a third visibility (#120); a share card (#139);
  structured data for a list; a list restored by the import; a skill that researches a curated list
  and hands the admin its lines, as `calendar-events` does for the calendar.
