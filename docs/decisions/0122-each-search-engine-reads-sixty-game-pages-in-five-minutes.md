# 0122. Each search engine reads sixty game pages in five minutes

**Status:** Implemented; proved only by a deploy of `Waf`, which is by hand (`infra/README.md`, "The challenge
on game pages"). Adds a sixth rule to the web ACL of
[0120](0120-a-search-engine-passes-the-challenge-once-aws-has-verified-it.md), whose §2 lets a verified search
engine by without bound. Part of [#446](https://github.com/ChronosSF/myvideogamelist/issues/446).

## Context

Read on dev between 28 December 2026 at 10:00 UTC and 31 December at 22:00:

- **0120 let by whom it meant to.** Applebot asked for about 30,300 game pages, bingbot for 532 and Googlebot for
  4, all verified. About 28,000 requests from 22,300 addresses were challenged, and three challenges were solved.
- **One verified search engine can spend the whole of the game pages' share.** That share is a page every two and
  a half seconds, 120 in five minutes ([0034](0034-failing-in-one-shape.md) §6). Applebot comes in
  bursts: in the five-minute windows it was seen in, the median was 22 pages, the 95th percentile 87 and the most
  126. Bingbot's most was 5.
- **Readers pay for it, because they draw on the same share.** 143 game pages were refused with a 503, all by that
  share and nearly all in two of Applebot's bursts, and the slowest twentieth took 6.7 seconds or more in them,
  where it is about one second otherwise. Browse and search refused nobody, which is the share at work.

## Decision

### 1. A rate rule over verified search engines, with a count for each

`pages-per-search-engine` counts requests for a game page from the crawlers `SearchEngines` names, once Bot
Control has verified them, and keys the count on Bot Control's `bot:name:` label. So Applebot's burst never
spends what Googlebot may ask for. Not on the address: a search engine comes from many.

Only the verified ones, so nobody can spend Google's count by taking its name. On dev, while a name alone still
passes the challenge (`Site.TrustsCrawlerNames`), a crawler that lies about its name is outside this rule. That
goes with the trial, and was never so on production.

### 2. Sixty in five minutes

Half the game pages' share, so one search engine at its limit leaves the other half to readers. It is 17,000
pages a day and twelve times the most bingbot has asked for in one window. Applebot passed it in 151 windows of
955. Two search engines at their limit together would take the whole share; none but Applebot has come near.

### 3. Past it, a 429 with `Retry-After`

A search engine cannot answer a challenge, and a 202 with nothing in it says nothing about pace. Google documents
429 as what slows its crawl, and that it speeds up again once the errors stop. It has no body, since only a
crawler is ever sent it.

### Considered and not taken

- **One count for all of them**, as Discord's is. Applebot's burst would then refuse Google.
- **A lower limit for Applebot alone.** The next search engine to come in bursts would need its own.
- **Taking Applebot off the list.** It is a real search engine and says who it is. Only its pace is a problem.
- **Raising the game pages' share.** It would come out of browse, search and members' releases.

## Consequences

- **It slows a crawler down; it does not meter it.** AWS WAF counts the requests it refuses too, so a search
  engine that keeps on above sixty is given nothing until it slows, rather than sixty every five minutes. AWS
  estimates the rate, and may take half a minute or more to notice it rise or fall.
- **A search engine held at 429 for days may drop pages.** Google says to answer that way for a day or two at the
  most. The refusals are the rule's `BlockedRequests` metric and are in the ACL's log. If a search engine wanted
  in the results is refused day after day, the limit is too low.
- **It reaches an environment by hand**, `cdk deploy Mvgl-<env>-Waf --exclusively`, and production's with its first
  `resume`. `dev-check.mjs` fails on the missing rule until then.
- **It costs $1 a month until 31 January 2027**, and nothing after.
