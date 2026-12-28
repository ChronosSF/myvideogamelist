# 0119. A game page is given to a browser that answers a challenge, on dev alone

**Status:** Implemented; proved only by a deploy of `Waf`, which is by hand (`infra/README.md`, "The
challenge on game pages"). Adds a second rule to the web ACL of
[0098](0098-one-rate-rule-at-the-edge.md), whose rate rule stands as it was. Settles dev's half of
[#446](https://github.com/ChronosSF/myvideogamelist/issues/446). **Since 2026-12-28 the challenge is
production's too**, with a search engine let by once AWS has verified it and Discord's preview by name
([0120](0120-a-search-engine-passes-the-challenge-once-aws-has-verified-it.md)), so §4's "dev, and not
production" and §6's end of the paragraph with the trial no longer hold.

## Context

- **Dev has been crawled since the middle of December 2026, and the crawl spends the whole IGDB budget.**
  Read from the API's logs on 27 December: about 1,000 IGDB calls in the half day of the 13th, 73,593 in one
  of the 16th, and 171,531 in the twelve hours to noon UTC on the 27th, 48,727 of them refused by our own
  limiter. The limiter sends four calls a second and queues sixty-four
  ([0034](0034-failing-in-one-shape.md)), so a full queue is a sixteen-second wait for whoever gets into it
  and a 503 for whoever does not. In those hours the home page took 16 to 32 seconds, and a member's
  upcoming releases up to 36.
- **It is one kind of request.** Of 500 requests AWS WAF sampled over three hours, 493 were for `/games/{id}`
  or `/games/{id}/yours`. A game page the API has not seen lately costs three IGDB calls.
- **The rate rule cannot see it.** The 500 came from 487 addresses in 65 countries, four at most from any one.
  0098 counts an address, and says of itself that it is for the careless and the greedy.
- **It does not run scripts.** The SSR server rendered about 50,700 game pages in six hours, and the API was
  asked for a game's member reviews 498 times. A browser asks for those once the page has hydrated
  ([0028](0028-a-games-community-view.md)), so about one page in a hundred went to one. None of
  the 500 sampled requests was for anything under `/assets/`.
- **It mostly does not say what it is.** About 23 of the 500 named a bot in their `User-Agent`. The rest gave
  an ordinary browser's.
- **Basic auth used to stand in the way**, and is off while the trial runs
  ([0101](0101-devs-basic-auth-comes-off-for-the-trial.md)).
- **What AWS says**, read in its documentation on 27 December 2026:
  - A rule's `Challenge` action lets through a request that carries an unexpired token, and goes on to the
    rules after it. Any other is answered 202 with `x-amzn-waf-action: challenge`, and the evaluation ends
    there. Where the request's `Accept` has `text/html` the answer is a page whose script answers the challenge
    and sends the request again.
  - It is to be used on `GET`s for HTML alone, since nothing else can run that page, and it needs HTTPS.
  - The token is a cookie, `aws-waf-token`, encrypted. It holds when the challenge was answered and what
    the script found out about the browser, which AWS calls "non-unique" and says "can't be mapped to an
    individual human being".
  - The time a token is good for is 300 seconds unless said otherwise, and at most 259,200.
  - The action can add to the request it lets through, and to nothing it answers with. A site that uses it,
    asked on the same day, answered a 202 with no `X-Robots-Tag` and no robots `meta` in the page.
- **What a search engine makes of a 202**, by Google's guide: it waits a while for the content, then passes on
  whatever it received. Its guide to `noindex` says a page it cannot reach can still be listed.
  - **The price:** $1 a month a rule and $0.40 a million challenges served, beside 0098's $5 and $0.60 a
    million requests. From 1 February 2027 AWS charges $0.01 an hour for the distribution an ACL protects,
    about $7.30 a month, and the same $0.60, and nothing for the ACL, its rules or a challenge.

## Decision

### 1. A second rule: a game page, as a document, is behind AWS WAF's silent challenge

`challenge-game-pages`, in `WafStack`. A person sees at most a moment of blank page, once a day, on opening a
game page from outside. A program that runs no scripts is given a 202 and no game, and the request never
reaches the SSR server, so it costs IGDB nothing.

**After the rate rule, never before it.** An unanswered challenge ends the evaluation, so a rate rule behind
it would never count the requests a flood is made of.

**Only game pages.** They are what is being taken and what costs three calls. The games page and a search
cost one, and every other public page none. If the crawl moves there, the rule's one pattern is what to widen.

### 2. A document alone: never `.data`, and never the API

The pattern is `^/games/[0-9]+(/yours)?/*$`. A move inside the site asks for
`/games/12.data` with `fetch`, which cannot run a challenge: it would be handed a 202 with nothing in it, and
the page would fail for a reader who came in by the home page and so holds no token. The pattern is anchored
at both ends for that reason, and `/api/` is outside it for the same one.

**Every spelling the page answers to is behind it.** React Router decodes a path and ignores its case and the
slashes after it, so the pattern is matched once the path is decoded and in lower case. The page's loader used
to read its id with `Number`, which takes `12.0`, `0xC` and `1e1` too; it takes digits alone now, and any other
spelling is a 404 that asks IGDB nothing.

**Whatever the method**, though AWS says to challenge only a `GET`. Its reason is that nothing else can run the
challenge, and no browser asks for a game page any other way, while a `HEAD` runs the page's loader and costs the
same three calls.

**The rule can still be walked around**, by a crawler that asks for the `.data`, that runs a browser, or that
calls itself a search engine (§4). It is the cheapest thing that stops the crawl there is, not the strongest
thing AWS sells.

### 3. An answer is good for a day

Not AWS's five minutes. A crawler able to answer once is able to answer again, so a short time would hold
nobody but a reader opening games from a search engine all evening.

### 4. Only where nothing is to be indexed, and a search engine is let by to be told so

`Site.ChallengesGamePages` is `!Site.Indexable`: dev, and not production, whose game pages are there to be
found ([0036](0036-what-a-crawler-is-told.md), [0069](0069-a-crawler-is-told-what-is-ours.md)).

**Dev keeps itself out of an index by answering `noindex`, and the challenge does not carry it.** A crawler held
at the 202 is in the place 0036 warns of: never told, and free to list the address. So a client that calls
itself `Googlebot`, `bingbot` or `Applebot` is given the page, whose `X-Robots-Tag` tells it. Google's guide and
Apple's both say they read that header; Bing's was not read for this.

**A name is all it goes by**, and anything can give one. Accepted on dev: nine in 500 of the crawl gave one of
the three, all of them Applebot, and a crawler that took to lying would show in the IGDB calls. It is not good
enough for production, which has to let the real ones by and nothing else, and which #446 is still open for. Bot
Control's common level, which verifies the ones it knows, is the first thing to look at there, and is within the
request price from 1 February 2027.

`scripts/site.mjs` restates the member, and CI holds it to each synthesis (`check-site.mjs`).

### 5. Counted, not logged

The ACL's log keeps what a rule blocked or counted. A challenge is neither, and a crawler is handed them by
the hundred thousand a day. The rule's metrics say how many were served and how many requests came with a
good token (`ChallengeRequests` and `RequestsWithValidChallengeToken`, in `us-east-1`).

### 6. The privacy page names the cookie

It said the site's cookies only keep somebody signed in, which stops being true. It now names
`aws-waf-token`, says whose check leaves it and what for, and says it is the trial's. The page is one page for
every environment, so that paragraph goes when the trial does, with *If you joined during the trial*.

### Considered and not taken

- **Basic auth again.** Free, and it would stop the crawl whole. It would also stop every tester without the
  pair, which is what 0101 took it off for.
- **Bot Control.** Its common level mostly recognises bots that say what they are, one in twenty here, for $10
  a month until February. Its targeted level looks for the ones that do not, for $10 a month and $10 a
  million requests: too much for dev.
- **A lower rate limit.** Four requests from the busiest address leave nothing to lower it to.
- **A line in `robots.txt`.** It is for a crawler that says who it is, and most of this one does not.
- **A share of the IGDB budget kept for signed-in readers.** Worth having whatever the edge does, since it
  would bound what any crawl costs a member. It is a change to the limiter and not to the edge, so not here.

## Consequences

- **It reaches dev by hand**, `cdk deploy Mvgl-dev-Waf --exclusively`, as every change to the ACL does. Merging
  this changes nothing on dev by itself, and until that deploy `dev-check.mjs` fails on the missing rule.
- **Deploy the client first, or the same day.** The privacy page is in the SSR image, and the cookie should
  not be set before the page that names it.
- **A link to a game page on dev has no preview**, on Discord or anywhere else: whatever draws one is given
  the challenge. Links to every other page keep theirs.
- **A game page on dev needs scripts.** A reader with them off, who could read the server's render before, is
  held at the challenge.
- **`dev-check.mjs` cannot open a game page**, not being a browser. It checks that it is refused one, and that a
  client calling itself Googlebot is given one with its `noindex`. It reads the page's cache policy
  from its `.data`, and asks what the edge does with a shared page of `/games`. That a browser gets through is
  for a person to see.
- **`/games/12.0` and its like are 404s**, in every environment, where they were second addresses for a game.
- **Awake, dev costs about $1 a month more**, and $0.40 for each million pages the crawl goes on asking for:
  at late December's rate of some 200,000 a day, about $2.40.
