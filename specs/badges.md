# Spec — Badges

Status: **proposed**. The shape and the look were agreed on 2026-12-26 (§2); everything else here is a
proposal until it is built. It is for after launch, and nothing waits on it. #137 builds it.
Relates to: ADR [0018](../docs/decisions/0018-append-only-status-event-log.md) (the event log), ADR
[0023](../docs/decisions/0023-profile-statistics-derived-at-read-time.md) (figures are derived when read),
ADR [0027](../docs/decisions/0027-usernames-and-public-profiles.md) §5 and §8 (what a profile publishes),
ADR [0035](../docs/decisions/0035-a-local-copy-of-what-igdb-said.md) (`CachedGames`), ADR
[0037](../docs/decisions/0037-a-tracker-import-carries-history.md) and
[0047](../docs/decisions/0047-a-playthroughs-dates-count-and-a-status-change-comes-first.md) (what an
import knows about dates), ADR
[0084](../docs/decisions/0084-the-readers-controls-in-the-hero-everything-else-in-tabs.md) §6 (what counts
as a game in a series), and [`profile-statistics-tiers.md`](profile-statistics-tiers.md) (free and paid).

---

## 1. What this is

A badge says something true and particular about a member's library: they have played games from twelve
countries, they finished every Metro game, they went back and finished one they had dropped. It is worked
out from what they already track. There is nothing to claim and nothing to fill in.

Two jobs, in this order:

1. **Say what a library says about its owner.** A profile today is counts. "Games from 30 countries" is a
   sentence somebody would show a friend.
2. **Suggest what to play next.** "2 of 3 Metro games" is a reason to start the third, and the site already
   holds the button that puts it on the Backlog.

## 2. What was agreed on 2026-12-26

| | Agreed |
|---|---|
| The character | Badges describe taste and curiosity, not volume. They go beyond #137's milestones, which stay as one family among several |
| No competition | No leaderboards, and nobody is ranked against anybody. Everything here is self-reported |
| Never for feeding the site | No badge for a number of scores or reviews: it would invite junk into the community averages |
| The first step | About ten badges on the profile, with progress on the unfinished ones, from data we already keep plus a studio's country |
| The second step | Completing a series or a studio, because it needs to know about games the member does not track |
| Playing to Finished in under a day | Becomes "One sitting": a playthrough that starts and finishes on the same day |
| An import | Earns its badges at once, and that is a feature: "here's what your library says about you" |
| The look | Die-cut stickers that get louder with each level, in four finishes. Pinned ones sit in the public profile's header, and a new one arrives in a toast (§9) |
| Pinning | Arrives with the first badges on public profiles, step 1b, so that the header is there from the start (§10, §12) |
| Flags | Passport's stamps carry the country's flag (§9.8) |

## 3. Rules every badge follows

A new idea is held to these before it joins the catalogue.

- **R1. It is worked out, never awarded.** The answer comes from the member's rows each time it is read, as
  every statistic does (0023, #137). Delete the game and the badge goes with it.
- **R2. It rewards playing, never data entry.** Scores, playtimes and playthrough types all feed figures the
  whole community sees (0016, 0025). A badge that counted them would pay people to make those figures worse.
- **R3. It never sends anybody to IGDB while they wait.** A badge reads `CachedGames` as it stands, stale or
  not. An outage costs a badge nothing.
- **R4. It shows its working.** Every badge can list the games behind it. One that cannot say why it was
  earned is only decoration.
- **R5. It never invents a date.** A badge earned by undated games has no date, and says nothing about it (§6).
- **R6. It says "played" or "finished" and means it** (§4).

## 4. Words

| Word | Means |
|---|---|
| **Played** | The game is in a list whose status is `IsStarted` (Playing, On Hold, Finished, Dropped), or has a playthrough. Backlog and wishlist games do not count |
| **Finished** | The game is in a list that `CountsAsCompletion`, has a playthrough with a finish date, or was once moved to such a list and is not in the Backlog now. Picking a game up again does not un-finish it, and sending it back to the Backlog does, which is how a mis-click is undone |
| **Studio** | A company IGDB credits as a developer of the game. Publishers do not count |
| **Series** | An IGDB `collection`, as on the game page. Never a franchise, which the release spec turned down as too broad (§3.2 there) |

Only games still in the library count. Deleting a game keeps its events (0018), so a badge reading the log
has to ignore games with no entry, or R1 does not hold.

Exploring counts what was *played*, because trying something from Finland and dropping it is still trying it.
Completing counts what was *finished*.

## 5. The catalogue

"Levels" are the counts at which a badge steps up. "Library A" is an import of 627 games, 614 of them
finished, and "Library B" 38 games kept by hand, 13 finished (§14). They are here so that no level is out
of everybody's reach or given away.

### 5.1 Step one

| | Badge | What earns it | Levels | A | B |
|---|---|---|---|---|---|
| B1 | **Passport** | Played games from this many countries | 3, 10, 20, 30 | 30 | 6 |
| B2 | **Regular** | Played this many games by one studio | 3, 5, 10, 20 | 20 (Capcom) | 1 |
| B3 | **All-rounder** | Played games in this many of IGDB's 23 genres | 5, 10, 15, 20 | 20 | 14 |
| B4 | **Time traveller** | Played games released in this many decades | 3, 4, 5, 6 | 5 | 3 |
| B5 | **One sitting** | A playthrough started and finished on the same day | 1, 5, 10 | 3 | 0 |
| B6 | **The long road** | A playthrough finished a year or more after it was started | 1, 3, 10 | 1 | 0 |
| B7 | **Fashionably late** | Finished a game twenty years or more after it came out | 1, 5, 10 | 3 | 0 |
| B8 | **Second chance** | Finished a game after dropping it | 1, 3, 10 | 0 | 0 |
| B9 | **On a roll** | Finished something every month, this many months running | 3, 6, 12, 24 | – | – |
| B10 | **Milestone** | Finished this many games | 10, 50, 100, 250, 500, 1000 | 614 | 13 |

- **Passport holds the "three games from France" idea.** It is one badge, and opening it shows a stamp per
  country, with its flag (§9.8). One game outlines a country's stamp and three ink it. Library A would hold
  thirty stamps, twenty-one of them inked, France among those with fourteen games. As separate badges that is
  twenty-one near-identical ones.
- **Regular is one badge too**, naming the studio played most and listing the rest. Library A has 34
  studios at five games or more.
- **One sitting is honest only up to a point.** Since 0097, a move to Playing and then to Finished offers to
  date both ends of a run, so somebody catching up on their logging can say "today" twice. They have then
  been asked twice and agreed twice, which is as good as any self-reported fact here.
- **B5, B6 and B7 need dates**, and most imported games have none: 161 of library A's 614 finished games
  carry a playthrough finish date. Their empty state says so, rather than implying nothing was done.

### 5.2 Step two: sets

| | Badge | What earns it | Needs |
|---|---|---|---|
| B11 | **Every one of them** | Finished every game of a series of at least three. One badge per series, named after it: "Every Metro game" | §7.2 |
| B12 | **The whole catalogue** | Finished every game of a studio that has made between three and fifteen | §7.2, for studios |
| B13 | **Then and now** | Finished a game and its remake or remaster | A game's type and parent in the local copy |
| B14 | **In order** | Finished a whole series in the order it came out | B11, and a finish date on every game |
| B15 | **From the list** | Finished every game on one of the site's own curated lists | #134's lists. No IGDB data at all, so it is the cheapest set there is |

**What "every game of a series" means.** IGDB's series are wide: the 285 behind the locally cached games hold
5,315 rows, and Super Mario alone has 59 released main games. So a series asks only for games that:

1. are main games, and not an edition of another (0084 §6). DLC, expansions, bundles, mods, ports, remakes
   and remasters are never asked for;
2. are out, and not cancelled, rumoured or offline (`game_status` 6, 7, 5), since a game nobody can play
   any more should not hold a badge back;
3. have at least **ten ratings** on IGDB, the floor browse's Popular order uses (0032).

Any version counts: finishing Resident Evil 2's remake is finishing Resident Evil 2.

The third rule is what makes the badge fair. Without it, "every Metro game" wants a VR spin-off with eight
ratings, "every Mass Effect" wants the phone game Infiltrator, and "every Max Payne" wants a phone port.
Library A completes nine series with no floor, eleven at five ratings and sixteen at ten.

It is not perfect. Knights of the Old Republic still asks for The Old Republic, an online game, and Uncharted
for Golden Abyss. A small admin card that leaves a game out of a series would settle those, kept in the
database like the site's other reference data. It waits until somebody complains.

**What "every game of a studio" means.** The same three rules, which give Supergiant 5 games, Arkane 6,
Larian 7, Remedy 9 and Naughty Dog 12. Valve has 26, FromSoftware 27 and Capcom 153. Those are what Regular
is for, and why B12 stops at fifteen.

### 5.3 Later, or for fun

| | Badge | What earns it | The catch |
|---|---|---|---|
| B16 | **Around the world** | Played a game from every inhabited continent | Library A has thirty countries and no South American one, so it is rare. It could be Passport's last level |
| B17 | **Off the beaten track** | Played games with fewer than ten ratings on IGDB | A game found early gets popular, and the badge would shrink for having been right |
| B18 | **Worth the wait** | Finished a game that sat in the Backlog for a year, or five | Needs both moves in the event log, so imports never earn it |
| B19 | **Out of the backlog** | Finished ten games that had each waited a month or more | As B18. "Emptied the backlog" was the first idea, but removing games would earn it |
| B20 | **Old friend** | Finished the same game twice or more | Few people log the second run |
| B21 | **Birthday party** | Finished a game on the anniversary of its release | Only where IGDB knows the day, not a month or a year |
| B22 | **Night shift** | Finished a horror game in October | Horror is an IGDB theme, not a genre, and the local copy has no themes |
| B23 | **Many hats** | Played on five platforms, or ten | Only playthroughs say what a game was played on. Library A names four |
| B24 | **Family tree** | Finished games from three generations of a console family | Needs platform families, which we do not ask IGDB for |
| B25 | **Hidden badges** | Any of the above, shown only once earned | One or two at most. A secret is fun once, and a page of question marks is not |

### 5.4 Turned down

| Idea | Why |
|---|---|
| A number of scores, reviews, lists or likes | R2 |
| "100 hours in one game", "ten completionist runs" | R2: a typed run with a duration goes straight into a game's community completion times |
| Your score against the critics' | R2, and #207 already has it as "Your hottest take", where nothing is earned by it |
| Daily visits | It rewards opening the site rather than playing, and turns a day off into a loss |
| Points, member levels, a leaderboard | §2. It would also be won by whoever imports the biggest file |
| Playing something in its release week | It rewards buying at full price. Fashionably late is the better joke |
| "Earned by 4% of members" | Not for now. Over a small membership it describes individuals, so it would need a floor, as 0094 gives every community figure |

## 6. Dates, and badges that disappear

**When a badge was earned** is the day its rule first became true, found by walking the member's dated
records in order. Dates come from where 0047 takes them: the status change if there is one, otherwise the
playthrough's own day. If a game the badge needs has no date, neither has the badge. It simply shows none.

**When a badge goes away:**

| What happened | What the member sees |
|---|---|
| They removed the game, or used Start over | The badge goes. It is their data (R1) |
| A new game in the series came out | It stays, dated: "Every Metro game, as of March 2026", with "1 more since: Metro 2039". The rule asks only for games that were out when the last one was finished |
| The same, but their finishes are undated | It turns back into progress, "3 of 4", because we cannot say when it was true |
| IGDB changed its mind: a studio's country, a series' members, a tenth rating for an old game | It can go, or come back. This is the weak point of not storing badges |

The last row is accepted for now. Storing would fix it by letting a badge outlive its evidence, which #137
turned down. If it turns out to annoy people, store the *set* it was earned with (the series, its game ids,
the day), and show it while the member's own finishes still cover that set.

## 7. Data

### 7.1 Step one: one more field, and the pins

Everything a step-one badge is worked out from is already in our tables or in `CachedGames`, except a studio's
country.

- Add `involved_companies.company.country` to `GameListFieldList`. `DeveloperDto.Country` already exists
  and has always been null. It has to be the list field list, not the detail one, or it never reaches
  `CachedGames` (0017).
- IGDB answers with a number, the ISO 3166-1 one: 250 for Arkane Studios, in France. Store the two-letter
  code, from a table in the server, and let the client name it with `Intl.DisplayNames` in English.
- The field needs no migration. The background refresh rewrites every cached row within a day (0052), and
  Passport fills in as it goes.

Pinning adds step one's only table, `UserBadgePins` (§10), in 1b. It holds what a member chose to show, never
what they earned, so R1 stands.

**Coverage is good where it matters.** 325 of the 386 studios behind the cached games have a country, and 661
of the 692 games with a studio have at least one that does. Across all of IGDB it is only about a third,
20,267 of 64,161, so a library of small obscure games will do worse. Passport says "from the games whose
studio's country we know".

### 7.2 Step two: who is in a series

A set needs the games a member does *not* track, which `CachedGames` never holds.

- The local copy of a game gains the ids of its series, and its `game_type`, `parent_game` and
  `version_parent`, so that versions can be folded.
- A new reference table, `CachedSeries`: the series id, its name, its members as `jsonb`, and `RefreshedAt`.
  It is not user-owned, so it has no cascade and no export entry, exactly as `CachedGames` has none.
- It is filled in the background, for series in which some member has finished a game, once a day, on
  `GameCacheRefreshService`'s pattern (0038, 0052). The 285 local series took fifteen batches of twenty,
  with a second page where a batch passed 500 rows.
- It needs an ADR: 0012 says not to add a table for data IGDB can give again. The argument is 0035's, that
  these pages have to survive an outage.

B12 would want the same for studios. Build it only if B11 is liked.

### 7.3 Two quirks to expect

- **IGDB splits studios.** BioWare and BioWare Edmonton are two companies, and nine cached games credit
  both. IGDB gives the second the first as its `parent`. Counting by each company as credited is right for
  step one. Merging by parent is wrong in general, because a parent is often a publisher.
- **IGDB can hold a game more than once.** Seven rows are titled exactly "Final Fantasy VII" (0040). A member
  who tracks one of the lesser ones would be told the series still wants the real one. The ten-rating floor
  keeps most such rows from being asked for, but nothing makes a finish of one count for another. Expect a
  few "it says I'm missing a game I finished" reports that are really this.

## 8. Server

- **`BadgeCatalogue`**: every badge as a key, its levels with the finish of each (§9.3), and a pure function
  from a member's facts to a count, the games behind it and the day it was earned. New badges are one entry
  here, and one drawing in the client.
- **`BadgeService`** reads the facts once (entries, events, playthroughs, cached games) and runs the
  catalogue over them in C#, for 0023 §2's reasons. It reads `CachedGames` rows directly, never through
  `GetGamesAsync`, which asks IGDB about stale ones (R3).
- **`GET /api/user/badges`**: the owner's, `no-store`. Each badge carries its key, level, finish, count, next
  level, day if any, and game ids, which Passport groups by country and Regular by studio. The levels and
  finishes travel with the answer, so the client never holds a copy.
- **`GET /api/users/{publicId}/badges`**: what §10 allows, cached as the profile's figures are, and the
  same 404 for a private profile. It is assembled field by field, not cut down from the owner's (0027 §8).
- **Cost.** Library A's cached rows are a little over a megabyte of JSON. Fine once in a while, and not on
  every page, so the badges are fetched where they are shown, and otherwise once a visit and after a move, for
  the toast (§9.6). If it is slow, read the four fields the catalogue needs rather than whole rows.
- **Tests** are plain unit tests of the catalogue, one per rule and one per catch in §5.

## 9. Where a member sees them, and how they look

### 9.1 Where

- **A Badges tab on My Profile**, `/user/badges`, between Your tracking and Settings (§9.7). Opening a badge
  lists its games (R4), and for a set, the missing ones with the usual wishlist and Backlog buttons (§9.8).
- **On My Profile itself**, one row of the best earned and the three closest to the next level, "Next up".
- **On the public profile**, in the header and in a row further down (§9.5).
- **When one is earned**, a toast (§9.6).
- **At the end of an import**, a link: "See what your library says about you". This is the best first
  impression the feature has.
- **On a game's page**, in step two: "Finish this and you've finished every Metro game". It is the reader's
  own, so it is drawn after hydration and never in the shared HTML.

All but three of these were mocked up on 2026-12-26, and what a build needs from the mockup is written below. The
row on My Profile, the import's link and the game page's line have not been drawn yet, and neither has any opened
badge but Passport.

### 9.2 Stickers

A badge is a **die-cut sticker**: a shape of its own with a paper border, stuck on slightly crooked in the
header and the toast. The shape comes first, so that two badges can be told apart before either is read.

- **The number on a sticker is the level reached, not the count**, and so is any part of it that fills in.
  Somebody with 614 finished games wears 500. The sticker then says the same to its owner and to a visitor,
  and never states the figure §11 keeps for the statistics. The count belongs in the words beside it.
- **It says nothing we do not know.** A playthrough has days and no hours, so One sitting carries no times.
  The mockup's "9AM–11PM" was a slip and is not to be built.
- **The words on it are decoration.** A badge's name and what earned it are always beside it as text, or are
  the accessible name of the button it is on, and the drawing is hidden from a screen reader.
- **Never a star**, which is the member's own score (0021), and **never a ribbon**, which would make it the
  favourite's rosette (0029).
- **A flag is a drawing, never an emoji**, because Windows does not draw flag emoji (§9.8).
- **"Sticker" is the look, never the word.** The site says **badge** throughout. "Achievement" already means
  Steam's and PlayStation's, which an import may one day bring in (#155).

They are SVG, set in the site's own faces (0075). The gradients and patterns the finishes use are drawn once
per page and shared, because an SVG id belongs to the whole document.

### 9.3 Four finishes

| Finish | What it is |
|---|---|
| *Not yet* | A dashed outline with the progress in it, "2/3". Only its owner ever sees one |
| **Flat** | One solid colour |
| **Halftone** | The same colour, with a second one coming up from the bottom in small squares |
| **Chrome** | Brushed silver |
| **Foil** | Holographic, under a grid of pixels like the page's own background. It shifts as the pointer moves, and holds still on a touch screen or where the reader asks for reduced motion |

The first level is always Flat and the last always Foil. Between them:

| Levels | Finishes, in order | Which badges |
|---|---|---|
| Three | Flat, Halftone, Foil | One sitting, The long road, Fashionably late, Second chance |
| Four | Flat, Halftone, Chrome, Foil | Passport, Regular, All-rounder, On a roll |
| Four, for Time traveller | Flat, Flat, Flat, Foil | Its stripes are its colours, and chrome would lose them. The stripes count the level instead |
| Six | Flat, Halftone, Halftone, Chrome, Chrome, Foil | Milestone |
| None: a finished set | Halftone | B11 to B15 |

**The colours are tokens of their own** in `theme.css` (0049), and they stay the same in every palette, as the
brand's do (0082): a sticker is an object lying on the page, not part of it. So its lime is not the primary,
which follows the reader's accent, and its paper is not `fg-strong`.

| | |
|---|---|
| Ink, for every line and word | `#141312` |
| Lime, vermilion, azure, pink, paper | `#9ae600`, `#ff5c35`, `#4db8ff`, `#ff9fce`, `#f3efe6` |
| The second colour in Halftone | Paper on lime and azure, pink on vermilion, vermilion on pink and paper |
| Chrome, from top to bottom | `#ffffff`, `#c9ced6`, `#f4f6f8`, `#9aa3af`, `#eef1f4`, `#ffffff`, `#b4bbc6`, `#f7f8fa` |
| Foil, repeating | `#7df3ff`, `#b9ff66`, `#fff27d`, `#ff9e7a`, `#ff8fd6`, `#a99bff` |

None of them means anything by itself. A pink sticker has nothing to do with the wishlist.

### 9.4 Each one's shape

| | Badge | Shape | Colour | What is on it |
|---|---|---|---|---|
| B1 | Passport | A postage stamp, perforated | Vermilion | The number of countries, over a globe |
| B2 | Regular | A loyalty card | Paper | Rows of punched holes, and the number |
| B3 | All-rounder | A wheel | Azure | A wedge per genre, 23 in all, filled up to the level |
| B4 | Time traveller | A rainbow | All five | A stripe per decade |
| B5 | One sitting | An armchair | Lime | "Same day" |
| B6 | The long road | A road sign, a diamond | Azure | A road winding off to the horizon, "365+" |
| B7 | Fashionably late | A bow tie | Lime | A clock for its knot |
| B8 | Second chance | An octagon | Vermilion | An arrow going round again, "Continue?" |
| B9 | On a roll | A flower of twelve petals | Pink | A dot filled per month, up to twelve, and the number |
| B10 | Milestone | A milestone | Paper | The number, "Finished" |
| B11 | Every one of them | A box set | Vermilion | A spine per game, and the series with its count along the bottom |

A box set was only drawn for three games. About six spines fit. Past that it needs a drawing with none, and a
title too long for its spine is left off it. B12 to B15 have no drawing yet.

### 9.5 On the public profile

**The pinned ones go in the header**, to the right of the name and bio, overlapping and tilted, like stickers
on the lid of a laptop. On a phone they sit under the bio and a little smaller.

- **At most six, with an arrangement for each number of them**, in the table below. One set of places for all
  would leave one or two pins stranded in a corner. The first pin is always the largest and lies on top. The
  order picks who goes where, so nobody places anything by hand and nothing overlaps badly.
- **Each is a button.** Hovering, focusing or tapping one names it in the line underneath, "Passport. Played
  games from 30 countries". Until then that line names the first. Under the pointer it lifts and grows.
- **With nothing pinned, the header is as it is today.** No empty places, and nobody else is told that pins
  exist.
- It is the same for every reader, so it is in the server's HTML and cached with the page. Only the foil's
  shift waits for the browser.

Each pin's left edge, top edge, size and tilt, in pixels, in a box 404 wide. On a phone all of it is drawn at 86%:

| Pins | Height | 1st | 2nd | 3rd | 4th | 5th | 6th | From the top |
|---|---|---|---|---|---|---|---|---|
| 1 | 250 | 84, 8, 236, −8° | | | | | | 1 |
| 2 | 246 | 8, 6, 220, −8° | 200, 40, 196, 7° | | | | | 1, 2 |
| 3 | 332 | 4, −8, 210, −8° | 212, 6, 180, 7° | 112, 160, 172, −4° | | | | 1, 3, 2 |
| 4 | 338 | 14, −10, 208, −8° | 216, 4, 176, 7° | 208, 172, 166, −10° | 50, 176, 160, 6° | | | 1, 4, 3, 2 |
| 5 | 336 | 20, −12, 206, −8° | 214, 10, 174, 7° | 232, 178, 164, −11° | 118, 142, 156, 5° | 0, 184, 146, −7° | | 1, 5, 4, 3, 2 |
| 6 | 326 | −8, −10, 176, −8° | 258, 0, 150, 8° | 256, 172, 152, −10° | 126, 160, 150, 5° | −6, 172, 142, −7° | 142, 14, 132, −4° | 1, 2, 4, 5, 3, 6 |

**"More badges" comes after the favourites and before the figures.** The favourites stay first: they are games
somebody chose to be looked at. It is every other badge a visitor may see (§10), five across, three on a
phone, each with its name and what earned it underneath. They are still, except for the foil.

### 9.6 The toast

It is the playthrough question's box (0097), in the same place, with the sticker stuck over its left corner. The
box comes up, then the sticker slams on and throws off a few pixels. With reduced motion, both are simply there.

| Occasion | Over the title | Title | Line |
|---|---|---|---|
| A new badge | New badge | Second chance | You finished a game you had once dropped. |
| The next level | Level 2 · Passport | 10 countries | Poland made it ten. Next at 20. |
| The last level | Top level · Passport | 30 countries | That is every level there is. It is foil now. |
| Several at once | 2 new badges | Fashionably late and One sitting | From finishing one game. |

- **One toast, however many badges.** It draws two stickers at most.
- **"See it"** opens the badge on the Badges tab.
- **Nothing is stored for it.** The client compares the member's badges from before the move with those after,
  so it needs the first lot in hand. It asks for them once a visit, quietly, and again after each move. If a
  move beats the first answer there is no toast, and the badge is simply on the tab.
- **It waits its turn.** It never covers the playthrough question, and comes after the answer, since a yes
  can be what earns One sitting. A yes also draws a confirmation, with "Add your hours" on it, and the badge
  waits for that to go as well, form included. The mockup skips that step.
- **Never for an import**, which has its own link, and never when a badge goes away (§6).
- Otherwise it behaves as that toast does: announced politely, taking no focus, gone after the
  confirmation's seven seconds, its timer stopped under the pointer or with focus inside, `F8` to reach it
  and Escape to close it.

### 9.7 The Badges tab, and pinning

Four sections, each opening with the heavy rule: **Pinned**, **Earned**, **Next up** (the three closest to a level)
and **Not yet**. The first arrives with pinning, in step 1b.

**Pinned** shows the header as a visitor gets it, and beside it the pins in order, a row for each of the six places.

- **The preview says what the visitor reads**, so Milestone is "Finished 500 games" there, while its card further
  down tells its owner 614. It uses the visitor's words, never the owner's.
- **Moving one is the control the backlog and the favourites have** (0054, 0064): drag its handle, press one handle
  and then another, or pick it up from the keyboard. There is no Arrange mode, since these are always a list.
- **With nothing pinned**, it says "Nothing pinned yet. Pin a badge below and it goes here, beside your name."
- **On a private profile** pins can still be chosen. The preview says that nobody else sees them, and links to the
  setting.
- **A pin whose badge has gone** (§6) is drawn for nobody else. Its row stays, says that the badge is no longer
  earned, and can be unpinned. It still takes one of the six, so a badge that comes back has its place.

**Earned** has a card for each badge: its sticker, its name, the owner's own count, a small square for each level with
the reached ones filled, and what is next. The loudest finish comes first.

- **Every earned badge has a Pin button**, on its card and where it is opened. Pinned, it reads "Pinned", with the
  place it has.
- **The button says what it gives away.** Regular's is "Pin and name Capcom", and a set's is "Pin and show it". A
  line above it says how things stand: "Visitors see this without Capcom until you pin it", or for a set, "Only
  you see this until you pin it".
- **A seventh asks which one comes off**, in a dialog holding the six. The new one takes the place of the one chosen,
  and "Keep all six" changes nothing.

### 9.8 A badge, opened

**It has an address of its own**, `/user/badges/passport`, inside the tab, so that the toast's "See it" and the back
button have somewhere to go. A set adds what it is about: `/user/badges/series/{id}`. One that is not earned yet
opens too, and shows what counts so far.

From the top: the sticker, large. The level reached, the name, what earned it, and anything the count leaves out
("Counted from the games whose studio's country we know"). The Pin button. Every level's sticker, side by side. Then
the games behind it, fifteen at first and the rest at a press. The mockup only says how many more there are.

**Passport's games come by country, as stamps**, ten to a row and three on a phone, the country with the most first.
Pressing one lists its games underneath. It opens on the first one. The mockup opens on France.

- **A stamp is a wide one with a perforated edge**: the flag, and under it the country's two letters and its number of
  games. The country's name is written below it.
- **Its paper is dark**: `raised`, a step up from the page, with the edge and the words in `fg-strong`. Cream paper,
  like a sticker's border, was tried first, and twenty-one bright stamps drew the eye away from their own flags. A
  faint light line goes round the flag, or a black stripe would run into the paper.
- **Those are the page's own tokens, so a stamp follows the reader's palette**, where a sticker keeps its colours
  (§9.3). A sticker is an object lying on the page, and the stamps are part of the page.
- **One or two games show the flag faded and no paper**, only the edge, in `fg-dim`, and the words in `fg-faint`. The
  third game brings the paper and the full colour. Faded and not grey: in grey a red and green flag goes blank, and
  Morocco's star vanished.
- **The flags are a set of files, served from our own origin** (0056's image policy needs no new host).
  [`flag-icons`](https://github.com/lipis/flag-icons) is MIT and has all thirty of library A's. The mockup's were drawn
  by hand.
- **Watch the weight.** Those thirty come to 310 KB before compression, and Serbia, Spain and Croatia, with their
  coats of arms, are 293 of it. Use a simpler drawing of those three. Only this page loads flags, and only those
  it shows.
- **We take the set as it comes**, with a flag for each code IGDB gives and no exceptions of our own. A flag can
  take a side where two letters do not, and one rule for all of them is the answer to that.
- **A code with no flag** shows its two letters where the flag would be.
- The flag is decoration (§9.2). The button is called "France, 14 games".

## 10. What a visitor sees

**A public profile shows how much somebody plays, and hardly ever what.** Its figures are counts, and the only
games it names are ones the member chose to put there: favourites, and what they have published. "Every Metro
game" names three games they finished, which is new.

So the line is whether a badge names something:

- **A badge that is only a count** (Passport's number, All-rounder, Milestone) is public when the profile is,
  as #137 has it. Visitors get no list of games behind it, and never see a badge that is not earned yet.
- **A badge that names a game, a series or a studio** is public only once its owner **pins** it. A default
  is not consent (0025, 0027 §5). Regular is shown to a visitor without its studio until pinned.

Pinning is also what puts a badge in the header (§9.5), whichever kind it is. It arrives in step 1b, with the
first badges a visitor can see. Until step two brings the sets, Regular is the only one that names anything.

- `UserBadgePins`: the member, the badge's key, what it is about (a studio id for Regular, a series id for a
  finished series, nothing for a count), and a hand-set position, whose order is the header's (§9.5). At
  most six, which the server holds to.
- A pinned Regular goes on naming the studio it was pinned with, whichever is played most later. That is the
  name its owner agreed to publish.
- It is a user-owned table and owes everything one owes: the cascade, the export manifest, `Cleared` in
  Start over, and the hand-order inventory with its range check, since pins are rearranged through the same
  store as the favourites (0024, 0054, 0064, 0095).
- From then on a badge's key is permanent, as a status key is.
- Unpinning takes something back from the public, so it is a withdrawal and goes to the edge as the others do
  (0058, 0081).

Public badges count only games a public profile may count, `PublicProfileContent.ShownEntries`. The "10
earned" beside the row counts only the badges on the page, or it would give away that others are hidden.

## 11. Free or paid

**Proposed: free, all of it.** Badges are made to be shown, as favourites are, and a profile worth sharing is
how the site gets found.

It does cross a line, so it has to be drawn on purpose. The tiers spec (§2) makes a count free, and anything
that reads the history back paid: a breakdown by genre, the longest streak. All-rounder and On a roll
both lean on those. The proposal is to name badges there as an exception, on one condition: a badge states
its level, never the paid figure behind it. "Twelve months running" is a badge. "Your longest streak is
seventeen months" stays in the statistics.

This has to be settled before #149 ships, because tightening it afterwards is what 0010 warns against. The
supporter badge (#201) is a different thing, a status somebody pays for. It sits by the name, never among these.

## 12. Order of work

| Step | What | Waits for |
|---|---|---|
| 1a | The country field, `BadgeCatalogue` with B1 to B10, the owner's endpoint, the ten stickers in every finish, the tab, an opened badge with Passport's flags, the row on My Profile, the toast, the import link | Nothing |
| 1b | Badges on public profiles (§9.5, §10): pinning, with its table, the tab's Pinned section and the Pin buttons, the header the pins fill, and the "More badges" row | Free or paid (§11) |
| 2a | `CachedSeries`, B11, the missing games with their buttons, the hint on the game page | The ADR in §7.2 |
| 2b | B12 to B15 | 2a being liked, and for B15, #134 |
| Later | Whatever in §5.3 still sounds good | |

Step one is useful alone. If it falls flat, there is one small table to remove, `UserBadgePins`, and nothing
earned to take back. 1a on its own adds no table.

## 13. Open questions

1. **Free or paid** (§11). Proposed: free.
2. **Does Dropped count as played?** Proposed: yes for exploring, never for completing (§4).
3. **Can a member turn badges off?** Some people dislike being gamified. Proposed: one switch in settings that
   hides them everywhere, built with step one, stored on the account.
4. **Should a finished series need every game, or say "most of"?** Proposed: every game, with progress shown
   from the third finished one on. Library A has 60 series at three or more.
5. **The names.** "Fashionably late" and "The long road" are first tries. They should sound like the site.
6. **Should a longer series be louder?** A finished set has one level, so three games and twelve look alike.
   Proposed: leave it, and see whether anybody minds.

## 14. Evidence, taken on 2026-12-26

From live IGDB responses and two libraries in the local development database. Library A was imported and
library B kept by hand. In §5.1 the countries and studios were counted over finished games, and the genres and
decades over played ones, so the real figures for Passport and Regular can only be higher. On a roll was not
measured.

| | |
|---|---|
| Games in `CachedGames` | 698, all of them answered by IGDB. 692 credit a developer, and 112 more than one |
| Studios behind them | 386, of which 325 have a country, across 31 countries |
| Games with a studio whose country is known | 661 of 692. For 636, every studio's is |
| `companies` with a developed game, in all of IGDB | 64,161, of which 20,267 have a country |
| Games with a series | 590 of 698, across 285 series. 52 are in more than one |
| Library A, series of three or more it has finished a game of | 170 with no floor, 154 at five ratings, 141 at ten |
| Of those, complete / one game short | 9 / 20, 11 / 21, 16 / 16 |
| Largest series, released main games, no floor / ten ratings | Sonic 99 / 54, Super Mario 59 / 49, Mega Man 54 / 28, Final Fantasy 51 / 37 |
| Studios, every credit / released main games / with ten ratings | Capcom 941 / 326 / 153, FromSoftware 164 / 87 / 27, Valve 91 / 27 / 26, Naughty Dog 72 / 17 / 12, Remedy 43 / 10 / 9, Larian 22 / 10 / 7, Arkane 31 / 7 / 6, Supergiant 6 / 5 / 5 |
| `game_status` ids | 0 Released, 2 Alpha, 3 Beta, 4 Early Access, 5 Offline, 6 Cancelled, 7 Rumored, 8 Delisted |
| `flag-icons` 7.10.0, 4 by 3 | 278 flags. Library A's thirty are 310 KB: Serbia 182, Spain 81, Croatia 31, and the other twenty-seven 17 together |
| Local playthroughs | 191, of which 82 have both dates, and 3 of those the same day |

Two libraries are not a membership. The levels in §5 are worth another look once real testers' lists can be
counted, in totals only (0051).
