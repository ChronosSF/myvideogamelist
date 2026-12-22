# 0117. A custom list is its owner's, private until published, and published at an address of its own

**Status:** Implemented (the first of [`specs/custom-lists.md`](../../specs/custom-lists.md)'s three steps). Builds on
[0010](0010-monetization-model.md) (the cap), [0018](0018-append-only-status-event-log.md) (a list is not a
status), [0024](0024-the-ownership-contract.md) and [0025](0025-playthroughs-and-reviews.md) (ownership),
[0027](0027-usernames-and-public-profiles.md) §6 and [0028](0028-a-games-community-view.md) (the gates),
[0054](0054-a-hand-arranged-order-is-a-sparse-position.md) and
[0064](0064-the-showcase-is-arranged-by-hand-and-shown-in-that-order.md) (hand order),
[0058](0058-a-withdrawal-leaves-the-edge-when-it-is-made.md) and
[0081](0081-a-withdrawal-is-never-refused-and-one-accounts-are-paced.md) (withdrawal),
[0076](0076-a-reader-reports-and-an-admin-withdraws.md) (moderation) and
[0096](0096-a-profile-is-addressed-by-a-public-id-with-its-username-after-it.md) (addresses).

## Context

Issue 134 asked for lists members make of their own: a name, a description, an order, a note beside each
game, private by default, publishable, with a page of their own, likeable and findable. The owner agreed
the shape on 2026-12-07 and it is written in the spec, which orders the build in three steps: the lists, the
admin's curated lists, then likes and discovery. This record is the first step's, and keeps the reasons that
would otherwise have to be worked out again from the code.

## Decision

### 1. A list is not a status, and needs no entry

`CustomLists` and `CustomListItems` are tables of their own. A game is in one status and on any number of
lists, putting it on a list has no *from*, and nothing about a list is a statistic, so nothing a list does
writes a `UserGameEvent` or an entry, and nothing about one is in the owner's history, which is about playing
(spec §2). A list may hold a game its owner never logged, which is why an item has no foreign key to the entry.
`GameId` is an IGDB id with no foreign key (0035), and the lists render through the game cache, so they survive
an IGDB outage. An id is not checked on the way in, as the wishlist's and the favourites' are not: a game the
cache cannot describe is skipped where it is drawn and still counted (the spec's §17, its working answer).

An item carries its own `UserId` and reaches its list by `(CustomListId, UserId)` (0025 §3), and is the third
hand-ordered table: the same sparse `Position`, written through `HandOrderStore`, moved on the client by
`useReorder` and `moveInHandOrder`, with the placed first and the rest oldest first. An order is not a
withdrawal and sends nothing to the edge.

### 2. Three gates, one predicate, and the profile's is in it

A list is shown to anybody but its owner only when it is public, its owner's profile is public, and no admin
has hidden it. `PublicProfileContent.PublishedLists` is that predicate, drawn in every public read's query.
Unlike `PublishedReviews`, it carries the profile's gate itself: a review is only ever read through a profile
already found public, while a list is also read by its own address, by the sitemap and by the report endpoint,
each of which would otherwise have to remember the owner. A private list, a hidden one, one on a private
profile, an id nobody holds and one that cannot be an id are the same 404.

Because profiles are private by default, the editor's visibility card says, where a list is made public, that
nobody can see it until the profile is public, and offers that change there and then (spec §6).

### 3. Addressed by its own id, at a short address, edited somewhere else

A list has a `PublicId`, drawn as a profile's is (0096), and the row's own `Id` never leaves the server, the
admin's acts included. Its published page is `/list/{listId}/{name}`, read from
`GET /api/published-lists/{listId}`: only the id is looked up, and any other spelling of the name, or none, is
a 301 kept by nobody. The name in the address is made on the client (`listSlug`): lower case, accents off,
every run of anything that is not a letter or digit one hyphen, letters of every script kept, sixty characters
at most; a name with no letter or digit at all has no segment, and the address ends at the id.

The owner chose this short address over nesting the page under `/u/{publicId}/{userName}/…`, which this step
first built: it is the link people share, and one id reads better than two. `/list/…` is not under the edge's
`/lists*` pattern, which passes the owner's pages through uncached, so a published page is kept at the edge
like any other; that pattern stays as it is.

The page is rendered anonymously and kept as a profile is (`CACHE_PROFILE`), so it cannot be the owner's editor.
The owner's pages are `/lists/own` and `/lists/own/{listId}`, and the published page shows its owner an Edit
link after hydration. `/lists` became tabs, "By status" and "Your own" (the spec's working labels, §17); the
third, members' lists, comes with step three.

### 4. What a list withdraws, and what its owner's events must name

The price of the short address is that no path a profile sends reaches it, so four things name it, each after
its commit and none able to fail the write (spec §11):

- **The list's own events** send `/list/{listId}*`, and the owner's profile's path beside it, whose lists section
  shows the list's name, description and first covers: made private, renamed, deleted, or edited while shown (a
  description or a note rewritten or cleared, or a game taken off), paced (0081); an admin's hide at once.
  Writing a description or a note where there was none, adding a game, and a new order take nothing back and
  send nothing. Making a list private is paced too, unlike a profile, because publishing a list is not limited
  and can be repeated freely, as a review can. Nothing is sent for a list on a private profile, which serves
  nothing and whose going private already named it.
- **The owner's events** send the path of every list the account has published now (public and not hidden)
  beside the profile's own: the profile made private or renamed, the account deleted, and its display name or
  picture changed or cleared, which the list's page shows beside the handle; a bio, which it does not show, sends
  the profile's path alone. The deletion reads them
  before the delete takes them.
- **A task's start** sends `/list/*` beside `/u/*`, and the lists sitemap files beside the profile files: an
  owner's at-once event that sends them can be waiting in the queue of a task that died, which is why the
  profile files are there. Four paths a start, where 0081 §2 had two.
- **The lists sitemap** (`/sitemaps/lists-N.xml`, a published list that holds a game, its lines the list's
  id and name) is kept for a profile's window and goes with the owner's three at-once events. A list withdrawn
  on its own may be named there for as long as the file is kept, which costs a crawler one 404.

**One send names one list, or all of them.** 0081 §5's sum held because everything an account withdraws is its
profile's one path. A list has a path of its own, and one deleted and made again has another, so a loop could put
any number of paths in the one invalidation its account has waiting, and spend the day's ceiling of 500 for
everybody. So `WithdrawalHold` turns more than one list's path in a send into `/list/*`. One account's day is then
at most:

| | Paths |
|---|---|
| Paced: 116 sends, the profile and a list path each | 232 |
| The profile made private, ten times, with both sitemaps' paths | 40 |
| Changes of case, three | 12 |
| A full rename, at most monthly, and the account deleted, once | 8 |

292 in all, under three fifths of the ceiling, where 0081 had about 150: two accounts looping all day would spend
it, where it took four. The cost of `/list/*` is every published list's page rendered again, and the edge keeps
those for five minutes anyway. Rejected: limiting how often an account publishes a list. A deletion sends its path
whether or not the list was ever public (0058 §1), so making and deleting private lists would have passed under it,
as would editing three published ones in turn.

### 5. A profile with a list is listed

`ListedProfiles` counts a published list that holds a game, so a profile whose only public content is a list
is in the sitemap and is not `noindex` (#346). The profile document carries how many lists a reader may see,
and the lists, newest published first with their first covers, are a request of their own beside the
favourites, failing alone.

### 6. Three an account, none for an admin, in one function

`CustomListPolicy` holds every limit, restated on the client under `serverMirrors.test.ts`: a name of 80
characters, a description of 500, a note of 280, 250 games, three lists an account. `CapFor(isAdmin)` is the cap,
null for an admin, whose curated lists open the feature (step two); a paywall later replaces that function and
nothing else, as `LookPolicy.CanChoose` is for looks. Two creates at the cap at once can both land, as two tags
can at theirs.

A name and a note are held to the tag's rules, now `OneLineText`, which `TagNamePolicy` delegates to: NFC,
whitespace folded, control and invisible formatting characters refused, so #348's characters are kept out of
every list from the start. A description keeps its line breaks as a bio does, and refuses the invisible
characters too, which a bio does not: it is shown beside a member's name on a page made to be shared.

### 7. A list is the third subject of a report

`ContentReports` gains a nullable, cascading `CustomListId`, a third filtered unique index, and a check rewritten
as `num_nonnulls(...) = 1`, since a `<>` between two null tests says "exactly one" only of two pointers. The
moderation card shows a reported list's name, description and every note, and an admin hides it, shows it again
or dismisses its reports, a hide needing an open report, as a review's does. A hidden list stays its owner's to
read, edit and delete, and the editor tells them it is hidden.

### 8. Kept by Start over, exported, not imported

Both tables are user-owned and cascade from the account (0024). Start over keeps them: it empties the record of
what was played, and a list is something its owner made (0095). The export carries two sections, the lists by
their public id and their items by the list's, positions as stored. The import does not read them back.

## Consequences

- A fourth hand-ordered table, a fourth report subject or a list's address moved again each has a test that
  fails first: `HandOrderTests`' inventory, `ContentReportModelTests`, and the withdrawal tests that name every
  path. An owner's event that the list's page shows and that does not name the lists leaves them stale at the
  edge for their window: a new one (a display name's colour, say) has to send `PublishedListsAsync`'s paths.
- The game page's hero clips what overflows it (`overflow: hidden`), so the "Lists" control's panel is drawn
  `fixed` from its button as it opens and closes on a scroll or a resize, as a native select's list does.
- Steps two and three add `FeaturedLists` and `CustomListLikes`, the admin's card, the browser at
  `/lists/community`, the home section and the game page's section. Nothing here needs changing for them but
  the third tab and the queries they add.
