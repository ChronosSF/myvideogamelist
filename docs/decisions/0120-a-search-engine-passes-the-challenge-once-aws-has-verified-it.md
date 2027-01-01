# 0120. A search engine passes the challenge once AWS has verified it

**Status:** Implemented; proved only by a deploy of `Waf`, which is by hand (`infra/README.md`, "The challenge
on game pages"). Puts the challenge of [0119](0119-a-game-page-is-given-to-a-browser-that-answers-a-challenge-on-dev-alone.md)
on production too, and supersedes its §4, which kept it on dev. Part of
[#446](https://github.com/ChronosSF/myvideogamelist/issues/446). Since
[0122](0122-each-search-engine-reads-sixty-game-pages-in-five-minutes.md) there is a sixth rule, which bounds how fast
each search engine §2 lets by may read game pages.

## Context

- **The challenge stops the crawl it was written for.** Deployed on dev on 27 December 2026 at 14:16 UTC. The
  crawl came back that night, from 23:50 to 05:00 UTC: about 16,000 challenges, none of them solved. In a sample
  of its last hour, 452 requests came from 452 addresses in 55 countries, in ordinary browsers' names. 182 game
  pages reached the server between 23:00 and 05:00, the usual trickle, and no IGDB call was refused.
- **Production is the same site and would be crawled the same way**, and its first deploy is near. 0119 left it
  out because the challenge let a search engine by on its name, which anything can give.
- **What Bot Control offers**, read in AWS's documentation and price list on 28 December 2026:
  - Its common level labels a request with the bot it comes from (`bot:name:googlebot`), what kind that is
    (`bot:category:search_engine`), and `bot:verified` when, for example, its address is in the ranges the bot's
    owner publishes. A request that claims a name and fails is labelled `bot:unverified`.
  - Its rules leave a verified bot alone, except those for AI, and add its labels all the same.
  - Googlebot, bingbot, Applebot and DuckDuckBot are verified, and so are Facebook's, X's, LinkedIn's and
    Telegram's previews. **Discord's is known and not verified**, nor are Slack's, WhatsApp's or Reddit's.
  - The categories are wide. PetalBot, Sogou and DataForSEO's crawler are verified members of `search_engine`,
    and Pinterest's of `social_media`: by its own account a web crawler, which indexes the sites it visits.
  - $10 a month for the ACL until 31 January 2027, the first ten million requests included, and nothing from
    1 February, when AWS folds it into the $0.60 a million every request costs.
- **The community is on Discord**, and a link to a game page posted there had no preview on dev since the
  challenge.

## Decision

### 1. The challenge is in both environments, and Bot Control in front of it

Five rules, the same in both: the rate rule (0098), Bot Control, two of ours described below, and the challenge.
Bot Control looks only at requests for a game page, and **the group is counted, so it refuses nobody**: its labels
are all it is here for, and an ACL that let it block would turn away whatever AWS next decides is a bot. It runs at
AWS's default version, unpinned, which has known every bot named here since the first.

### 2. A search engine is let by on its address, by a list of names

A request passes with `bot:verified` and one of five names: Googlebot, bingbot, Applebot, DuckDuckBot, and the
inspection tool Search Console fetches a page with. **Not the category**, which would let by crawlers this site
gets nothing from, at three IGDB calls a page. Another search engine is one more name in `SearchEngines`.

**Dev goes on trusting a name as well**, `Site.TrustsCrawlerNames`, until this has been seen to work there. A
rule that only counts, `unverified-search-crawlers`, records each request that gives a search engine's name and
is not verified, in both environments. On dev it answers the question production depends on, whether AWS knows
the real ones; afterwards it says how many lie. The trial is in `infra/README.md`, and has to be read before
production is opened, because dev is parked once it is.

### 3. Previews: the verified ones pass, and Discord's by name, thirty in five minutes

Facebook's, X's, LinkedIn's and Telegram's previews pass once verified, by name as a search engine does
(`LinkPreviews`): each fetches a page when somebody posts a link to it. Not by the `social_media` category, which
this was written with at first: review found that it would let Pinterest's crawler walk every game with nothing but
the rate rule to bound it. TikTok's is in that category too and is left out, since nothing of TikTok's says what
it fetches or when. Discord's cannot be verified, so its name alone lets it by, and `discord-previews` bounds what that is worth: past thirty
requests in five minutes, from every address together, it is challenged like anything else. Thirty pages are ninety
IGDB calls of the 1,200 that five minutes allow, so a crawl that takes Discord's name gets little and costs the
site less than a tenth of its budget. Slack's, WhatsApp's and Reddit's links have no preview of a game page.

### 4. The privacy page stops calling it the trial's

The cookie is set on production too, so neither the sentence that names `aws-waf-token` nor the short version at
the top of the page says "during the trial" any more, and neither goes when the trial does.

### Considered and not taken

- **The search engines' published addresses, in an IP set of ours.** Google's list had 317 ranges and was three
  days old when read. It is a list to keep fresh for ever, where AWS keeps its own.
- **Leaving game pages out of every index, and challenging everybody.** A search engine has to be given a page to
  read its `noindex`, so it would have to be let by all the same.
- **Bot Control's targeted level.** For crawlers that run a browser. $5 a million requests from February, for a
  crawl nobody has seen here.

## Consequences

- **It reaches an environment by hand**, `cdk deploy Mvgl-<env>-Waf --exclusively`, and production's with its
  first `resume`. `dev-check.mjs` fails on the missing rules until then.
- **Until February the ACL costs about $20 a month awake** where dev's cost $7, by the hour: $5, $1 for each of
  five rules, and $10. After, about $7.30 and the requests.
- **An AI crawler is refused game pages and nothing else**, since none is on the list. Every other page is open to
  it, and to everybody: the lists and profiles render from our own tables and cost IGDB nothing.
- **The rule can still be walked around** by a crawler that asks for `.data` or runs a browser (0119 §2). Bounding
  what that costs everybody else is the API's to do, by keeping part of the IGDB budget from game pages.
- **Which game pages an index should hold is not decided here.** This only lets a search engine read them.
