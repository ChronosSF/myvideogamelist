---
name: curated-list
description: Researches one of MyVideoGameList's own curated game lists, or several, and hands the owner one block of text a list, ready to paste into the admin page's Curated lists card - the name, the description, whether it is ranked, and every game by its IGDB id with a note. Use when asked for a curated list, a list on a theme for the site, or what to paste into the Curated lists card.
argument-hint: "<theme> [; <another theme>] [<n> games] [ranked]"
---

# Curated list

The site has lists of its own, "Curated by MyVideoGameList" (`specs/custom-lists.md` §13). The owner makes
one by pasting a block of text into the **Curated lists** card on the admin page. This skill writes the block.

Given one theme, answer with one block. Given several, answer with one block each. The answer is a
suggestion: you research and report, and the owner pastes it, looks at the covers in the editor and publishes.

## Ground rules

- **Research only.** Change no file and write nothing into the repository. Put working files in your
  scratchpad. Never sign in to the site, use a credential, post anything or touch AWS. Reading the site's
  public pages and its public API is fine, a few requests at a time.
- **An id goes into a block only once you have seen it with its title in a live response in this session.**
  Never from memory, however sure you are, and never from another site. An id from memory is usually a real
  game, only the wrong one, and the card cannot tell.
- **The words are yours.** Write the name, the description and every note for this list. Copy nothing from a
  store page, a review or anybody else's list, and quote nobody.
- **Say only what you know is true of the game.** A length, a player count, a platform or a plot point in a
  note is a fact: check it on a page you open this session, or leave it out. A note spoils nothing. The
  game's own entry on the site is the first place to look: `curl -s https://dev.myvideogamelist.net/api/games/<id>`,
  whose `description` is IGDB's summary, beside `genres`, `platforms` and `releaseDate`.
- **Keep the owner's name and email out of every request** to an outside service.

## 1. Confirm what the card takes

This held on 2026-12-22. Before using it, re-read the files below, and where they differ the files win.

| Line | Takes |
|---|---|
| `name:` | Required, once. At most 80 characters |
| `description:` | Optional, once. One line, at most 500 characters |
| `ranked:` | Required, once. `yes` or `no`. `yes` numbers the games on the page, in the lines' order |
| A game | An IGDB id, alone or followed by ` \| ` and a note of at most 280 characters |
| `#` and anything | Says nothing. Put each game's title on one, above its id |
| An empty line | Says nothing |

- The three head lines come above every game, in any order.
- A list holds at most 250 games, each once.
- A name, a description or a note with an invisible formatting character in it, such as a zero-width space,
  is refused.
- One wrong line and nothing is made: the card names every problem by its line.

Re-read these files:
- `MyVideoGameList.Server/Services/CuratedListBlock.cs`, the parser, which decides what a line is
- `MyVideoGameList.Server/Models/CustomListPolicy.cs`, the limits
- `MyVideoGameList.Server/Models/OneLineText.cs`, the characters a name and a note refuse

## 2. Choose the games

- **Start from the theme.** Decide in one sentence what puts a game on this list and what keeps one off, and
  hold every game to it. The report says that sentence.
- **How many:** what was asked for. Otherwise ten to fifteen, and fewer rather than one that does not
  belong. The site shows a list among others only from five games up (spec §10).
- **Mix it.** Games most readers know beside a few they do not, and not all from one series, studio or year
  unless that is the theme.
- **Ranked only when asked, or when the theme is an order** ("the best", "where to start"). The order of the
  lines is the order on the page either way, so open with a game that says what the list is.
- **Only released games,** unless the theme is what is coming.
- Roundups and other people's lists are leads for what to look at, never a list to copy.

## 3. Find each id

Ask the site's public search, one title at a time:

```
curl -s -G "https://dev.myvideogamelist.net/api/games" --data-urlencode "search=<title>"
```

- **Send no cookie.** The endpoint is anonymous. If the site does not answer, say so and stop, rather than
  take ids from anywhere else. Its ids are IGDB's, so they are the same on every deployment.
- **The answer** is `items`, twenty at a time, and `hasMore`. For the next twenty add `offset=20`. Read `id`,
  `title`, `releaseDate`, `ratingCount` and `platforms` from each.
- **IGDB holds a row per release, not per game.** Of several rows with the game's title, take the one most
  people track: the highest `ratingCount`, where null is none. On 2026-12-22 a search for "final fantasy vii"
  gave nine rows titled exactly "Final Fantasy VII", and `427`, with 1643 ratings, was the game; the others
  were re-releases and stubs. Say in the report where you had to choose.
- **Check the year.** A remake, a remaster or an unrelated game can share a title. The row's `releaseDate`
  has to be the game you mean.
- **A search that misses** may want the title as IGDB writes it: try it without the subtitle, or with the
  numeral written the other way. A game you cannot find is left out, and named in the report.
- **A game filed under another name.** IGDB titles some rows by a regional name: on 2026-12-22 the original
  Final Fantasy VI was `426`, titled "Final Fantasy III", its American name, and the rows titled "Final
  Fantasy VI" were re-releases with a few dozen ratings. The page shows the row's title, so a row whose
  title would read as a different game is not taken silently: leave the game out and put it under "Left
  out", with the ids, as the owner's call.

## 4. Write the words

In the site's voice: plain, friendly and short, as one player to another, in British spelling.

- **Name:** what the list is, as somebody would say it. "Short games for a long weekend", not "Top 10 Best
  Short Games (2026)".
- **Description:** one or two sentences on what is on it and who it is for.
- **Notes:** one sentence each on why this game is on this list, not what the game is. A note may be left
  out, and a list where every third note says the same thing should lose some.
- Avoid praise that would fit any game: "a must-play", "a masterpiece".
- Name no store, price or sale, which go out of date, and nothing that needs "recently" or "this year".

## 5. Check before reporting

Check the finished blocks with a short script in your scratchpad, not by eye:

- Every id in the block was in a response you saw this session, and the title on the `#` line above it is
  that row's `title`.
- No id is twice in one block.
- The name, the description and every note are inside their limits, and hold no invisible character.
- Every line is a head line, a game, a `#` line or empty.

## The report

For each list, in this order:

1. **The block,** in a code fence of its own with nothing else in it, so that it can be copied whole.
   This is the shape, with made-up ids:

   ```
   name: Short games for a long weekend
   description: Ten games you can finish between Friday night and Sunday.
   ranked: no

   # The first game's title
   1001 | Four hours, and the last one stays with you.
   # The second game's title
   1002
   ```

2. **What puts a game on it,** the one sentence.
3. **Where you chose between rows,** a line each: the title, the id taken, and what it was chosen over.
4. **Left out,** if anything: a game that belongs and could not be found, or one that is the owner's call.

End with what you could not check. Stop there. The owner pastes the blocks and publishes the lists.
