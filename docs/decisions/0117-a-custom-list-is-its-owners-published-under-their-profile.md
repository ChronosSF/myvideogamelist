# 0117. A custom list is its owner's, private until published, and published under their profile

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

### 3. Addressed by an id, published under the owner's profile, edited somewhere else

A list has a `PublicId`, drawn as a profile's is (0096), and the row's own `Id` never leaves the server, the
admin's acts included. Its page is `/u/{publicId}/{userName}/lists/{listId}/{name}`: only the two ids are looked
up, and any other spelling of either name, or none, is a 301 kept by nobody. The name in the address is made on
the client (`listSlug`): lower case, accents off, every run of anything that is not a letter or digit one
hyphen, letters of every script kept, sixty characters at most; a name with no letter or digit at all has no
segment, and the address ends at the id.

The page is rendered anonymously and kept at the edge as a profile is (`CACHE_PROFILE`), so it cannot be the
owner's editor. The owner's pages are `/lists/own` and `/lists/own/{listId}`, which the edge passes through
uncached, and the published page shows its owner an Edit link after hydration. `/lists` became tabs, "By status"
and "Your own" (the spec's working labels, §17); the third, members' lists, comes with step three.

The page lives under its owner's profile address on purpose: every withdrawal of the profile already
invalidates `/u/{publicId}*` (0058), so a list leaves the edge with its owner's profile at no cost and with no
path of its own.

### 4. What a list withdraws, and the lists sitemap beside the profile files

`ProfileWithdrawals.ListWithdrawnAsync` sends the owner's profile path after a commit, and none of it can fail
the write. A list made private, renamed or deleted is withdrawn, and so is one edited while shown: a description
or a note rewritten or cleared, or a game taken off. Writing a description or a note where there was none, adding
a game, and a new order take nothing back and send nothing. All of the owner's are paced (0081). Making a list
private is paced too, unlike a profile, because publishing a list is not limited and can be repeated freely, as
a review can. An admin's hide goes at once.

The lists sitemap (`/sitemaps/lists-N.xml`, a published list that holds a game) is kept for a profile's window,
as the profile files are, and every line names a profile and a list's name. So `/sitemaps/lists-*` goes with a
list made private, renamed, deleted or hidden, and with each of the three profile events that already took the
profile files: made private, renamed, deleted. A task's start sends it too, beside every profile and the profile
files, since a task that died could have held a paced list withdrawal: three paths a start, where 0081 §2 had
two.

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

- A fourth hand-ordered table, a fourth report subject or a list's address under some other prefix each has a
  test that fails first: `HandOrderTests`' inventory, `ContentReportModelTests`, and the withdrawal tests that
  name every path.
- The game page's hero clips what overflows it (`overflow: hidden`), so the "Lists" control's panel is drawn
  `fixed` from its button as it opens and closes on a scroll or a resize, as a native select's list does.
- Steps two and three add `FeaturedLists` and `CustomListLikes`, the admin's card, the browser at
  `/lists/community`, the home section and the game page's section. Nothing here needs changing for them but
  the third tab and the queries they add.
