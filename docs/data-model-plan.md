# Data model plan

The tables the product still needs, organised by what has to be persisted, and the two
constraints every table answers to. The tables that exist are the EF model —
`ApplicationDbContext` is the truth, and the records in `docs/decisions/` say why each has the
shape it has. What is still to be built is tracked as GitHub issues; this document is the schema
those issues imply, cross-cut by table, so that a column is not discovered missing after it is
expensive.

## Why a table gets missed

Two failure modes, and only one of them is about forgetting a column.

**Data that cannot be backfilled.** Most schema gaps are recoverable: add a column, ship a
migration, users fill it in. History is not — a status change applied as an in-place `UPDATE` is
never written anywhere, and no later migration can recover it. That is why `UserGameEvents` went
first ([0018](decisions/0018-append-only-status-event-log.md)), and it is the test to apply to any
table below: *if this arrives a year late, is anything lost?* A timestamp on a new relation passes
it cheaply, which is why the wishlist and favourites write no events
([0022](decisions/0022-entry-surrogate-key-and-the-wishlist-axis.md)).

**Cross-cutting constraints.** Account deletion and data export are obligations on *every*
user-owned table, including the ones added a year from now. `UserOwnedDataTests` makes the
omission fail the build rather than a compliance review: an entity carrying a `UserId` must
cascade from `AspNetUsers` on that column and be registered in `UserDataExporter.Manifest`, in
both directions ([0024](decisions/0024-the-ownership-contract.md)); a child of another user-owned
table carries its own `UserId` and reaches its parent through a composite key
([0025](decisions/0025-playthroughs-and-reviews.md)). Every table below that holds a user's data is
subject to both.

## The five statuses

Seeded, system-owned, and the source of every statistic. A game is in exactly one of them; the
flags exist so that no query hardcodes a list of keys
([0018](decisions/0018-append-only-status-event-log.md)).

| Key | Default name | Order | Started | Terminal | Completion |
|---|---|---|---|---|---|
| `backlog` | Backlog | 1 | — | — | — |
| `playing` | Playing | 2 | ✓ | — | — |
| `on_hold` | On Hold | 3 | ✓ | — | — |
| `finished` | Finished | 4 | ✓ | ✓ | ✓ |
| `dropped` | Dropped | 5 | ✓ | ✓ | — |

A sixth status is two lookup rows and no migration of user data: the flags carry it into every
aggregate, the per-list preference tables are created lazily per status
([0020](decisions/0020-list-view-preferences-in-the-database.md),
[0031](decisions/0031-a-list-rename-is-a-label-its-owner-sees.md)), and a rename changes a label
and never what a list means.

## Tables still to build

None of these changes an existing shape — the surrogate key
([0022](decisions/0022-entry-surrogate-key-and-the-wishlist-axis.md)) was the last structural
change — so each can follow its own feature. The last column is the issue that builds it.

### Account and identity

| Table / change | Notes | Issue |
|---|---|---|
| `ApplicationUser` + `Region`, `Currency` | ITAD is region-aware and a EUR user must not be shown USD prices | #132 |
| `ExternalAccountLinks` | `(UserId, Provider, ExternalId)`. Identity's `AspNetUserLogins` covers OAuth sign-in, but a SteamID64 held for *import* is not a login credential and does not belong there | #124 |
| A `friends` value on `ProfileVisibility` and `Review.Visibility` | One additive migration in each of two columns; the "narrower wins" rule in [0027](decisions/0027-usernames-and-public-profiles.md) already says how they combine | #120 |
| A username history table | Tombstones on released names, so a rename cannot hand somebody's inbound links to a stranger. A bigger commitment than the rename cooldown that makes its absence survivable ([0027](decisions/0027-usernames-and-public-profiles.md)) | #146 |

### The tracker

The backlog's own order shipped as `UserGameEntries.Position` with #116: nullable, sparse, a place in
the list the entry is in now and cleared by any change of list, with the numbers computed on the client
and stored as sent ([0054](decisions/0054-a-hand-arranged-order-is-a-sparse-position.md)). Nothing
statistical or public reads it; the export carries it.

The favourites' order shipped as `UserFavourites.Position` with #117, on the same pattern: the placed
first, then the rest newest first, and published on the public profile as an order, never as the
numbers ([0064](decisions/0064-the-showcase-is-arranged-by-hand-and-shown-in-that-order.md)). The export
carries it as stored.

`Tags` and `UserGameEntryTags` were on this list and shipped with #135
([0065](decisions/0065-tags-are-the-owners-own-words.md)). A tag is its owner's — a name unique per
account without regard to case, never a global vocabulary — and the link carries its own `UserId` and
reaches both the entry and the tag through composite keys, so one account's game can only ever carry that
account's tags. Both cascade from the account, both are in the export, by the tag's name rather than its
id, and nothing public reads either. A tag change writes no event: the link's `AddedAt` is its history.

### Community

`Reviews` is a tracker table — writing one is part of tracking a game. What belongs here is
everything built *on top of* other people's reviews and lists.

| Table | Notes | Issue |
|---|---|---|
| `ReviewVotes` | `(UserId, ReviewId, IsHelpful)`. The game-page review list ships without it, most recent first ([0028](decisions/0028-a-games-community-view.md)) | #121 |
| `UserFollows` | `(FollowerId, FolloweeId, CreatedAt)`. The activity feed needs no table of its own — it is `UserGameEvents` joined to this. It has to read `Origin`: an imported status has no event behind it ([0026](decisions/0026-a-library-import-records-ownership-not-history.md), [0037](decisions/0037-a-tracker-import-carries-history.md)). The owner's history ([0062](decisions/0062-the-history-is-three-rows-unioned-and-what-has-no-moment-has-no-item.md)) also unions scores and run dates, a shape the feed could take; whether followed people's scores and dates are theirs to publish is #120's question | #120 |
| `CustomListLikes` | `(UserId, CustomListId, CreatedAt)`: the **liker's** row, as a report is the reporter's, cascading from the liker's account and from the list. Step three of [`specs/custom-lists.md`](../specs/custom-lists.md) | #134 |
| `FeaturedLists` | `(CustomListId, FeaturedAt)`: reference data, as `ComingSoonPicks` is, written only by the admin page and cascading from the list. Step three of the spec | #134 |

`CustomLists` and `CustomListItems` shipped with the first step of #134
([0117](decisions/0117-a-custom-list-is-its-owners-private-until-published-at-an-address-of-its-own.md)), amended from this
plan. A list is `(Id, UserId, PublicId, Name, Description, Visibility, IsRanked, CreatedAt, UpdatedAt,
PublishedAt, HiddenAt)`: a `PublicId` in place of the `Slug`, since a list is addressed by an id that
never changes and its name in an address is for people; `PublishedAt` stamped once, so "newest" can be
built on it; `HiddenAt`, moderation's gate (0076). An item is `(CustomListId, UserId, GameId, Position,
Note, AddedAt)`, carrying its own `UserId` and reaching its list by `(CustomListId, UserId)`, the third
hand-ordered table. Private by default, three an account and none for an admin, both tables kept by
Start over, both in the export; a list is also the third subject of `ContentReports`. The second step
added `IsCurated`, the mark on the site's own lists
([0118](decisions/0118-a-curated-list-names-the-site-and-no-public-answer-its-owner.md)).

**Custom lists are a different relation from the five statuses, not a sixth one.** They differ in
shape, not just in policy:

| | The five statuses | Custom lists |
|---|---|---|
| Cardinality | Exactly **one** per game | **Many** per game |
| Meaning | Progress | Curation |
| Transition | `backlog → playing` has two endpoints | Being added to a list has no *from* |
| Statistics | The canonical source | Not meaningfully aggregatable |

Forcing both into one table means nullable columns on every row and a discriminator every
statistical query has to filter on, so `UserGameEvents` stays typed and narrow
([0018](decisions/0018-append-only-status-event-log.md)). The feed unions
`CustomListItems.AddedAt` with the events at query time; a denormalised feed table, if one is
ever needed, is then a performance change made with full history in hand.

The owner's history is the same kind of union, over the three kinds of record that exist
([0062](decisions/0062-the-history-is-three-rows-unioned-and-what-has-no-moment-has-no-item.md)):
the events, a score at the entry's `ScoredAt`, and a playthrough's `StartedOn` and `FinishedOn`,
one `UNION ALL` paged by a cursor. `ScoredAt` is the one column it needed, and it passes this
document's test only from the day it shipped: no row recorded when an earlier score was given, so
those scores have no moment and no backfill invents one. Custom-list additions are not in it: #134
decided that history is about playing (`specs/custom-lists.md` §2), so `CustomListItems.AddedAt` is a
branch for the feed, not for the owner's history.

### Notifications and prices

| Table | Notes | Issue |
|---|---|---|
| `Notifications` | `(Id, UserId, Type, Payload jsonb, ReadAt, CreatedAt)` | #122 |
| `NotificationPreferences` | Per type, per channel. A table rather than columns on the user, because the type list grows | #122 |
| `PriceAlerts` | `(UserId, GameId, ThresholdCents, Currency, IsActive, LastNotifiedPriceCents)`. The last column makes alerting idempotent without storing price history. The free tier caps at five | #132 |
| `PriceHistory` | Only if the paid history charts need more than ITAD returns on demand. ITAD serves history itself, so **defer this** and re-fetch rather than mirror their database | #131 |
| `EmailDeliveries` | Dedupe and retry for release and price emails. Needed as soon as an email sender exists | #100 |

### Billing

| Table | Notes | Issue |
|---|---|---|
| `Subscriptions` | `(UserId, StripeCustomerId, StripeSubscriptionId, Status, Tier, CurrentPeriodEnd, CancelAtPeriodEnd, GraceUntil)`. Entitlement is read from here, never inferred from Stripe per request ([0010](decisions/0010-monetization-model.md)); the statistics tiers (#149, `specs/profile-statistics-tiers.md`) are its first consumer, on a configuration-backed stand-in until it exists | #142 |
| `StripeWebhookEvents` | Processed event ids, for idempotency. Stripe **redelivers** webhooks; without this a retry double-applies a lifecycle event. Not user-owned | #142 |
| `FeatureFlags` | So free-tier limits are tunable without a deploy. Not user-owned | #142 |

`ImportJobs` was on this list as the record of whether a free user has spent their one-time
import. It shipped as `ImportJob` with the tracker import
([0037](decisions/0037-a-tracker-import-carries-history.md)); the entitlement question is
`specs/csv-list-import.md` §8.

`CuratedEvents` and `ShowcaseNames`, the release calendar's hand-entered reference data, were on
this list too and shipped with its admin page (#163,
[0042](decisions/0042-admins-are-named-in-configuration.md)). They are system-owned, so neither
carries a `UserId` column — not even for an audit trail, which `UserOwnedDataTests` would take for a
user's data.

## Deliberately not in the database

Recorded so nobody "completes" the schema by adding them:

- **Steam news, and IGDB's answers behind the home page's panels** — derived, regenerable, TTL'd. `IMemoryCache`, moving
  to Redis ([0012](decisions/0012-steam-news-without-a-database.md)).
- **A user's connected releases** — asked of IGDB on request and cached in memory for the same
  reason ([`specs/release-timeline-and-calendar.md`](../specs/release-timeline-and-calendar.md)
  §8.1). Only the curated events are stored.
- **The IGDB access token** — cache only.
- **Current prices** — cache. Only alert thresholds and last-notified prices are durable.
- **Data Protection keys** — outside the application's tables
  ([0007](decisions/0007-aws-target-architecture.md)); exactly where is a deployment decision.

The IGDB→Steam AppID map is the ambiguous one: regenerable, so 0012 keeps it in cache — but
since `CachedGames` exists ([0035](decisions/0035-a-local-copy-of-what-igdb-said.md)) it is also
just another IGDB-sourced field of a cached game. Both records leave it parked; it is
#145.
