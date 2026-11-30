# 0112. The documents carry the API's HSTS, added at the edge, and nothing else with it

**Status:** Implemented; proved only by a deploy of `App`, in each environment.
[#436](https://github.com/ChronosSF/myvideogamelist/issues/436), part of
[#109](https://github.com/ChronosSF/myvideogamelist/issues/109). Keeps the HSTS that
[0033](0033-what-the-api-refuses.md) set and [0066](0066-a-holding-page-until-production-takes-the-domain.md)
§6 sent from the apex, and leaves [0053](0053-a-documents-scripts-carry-its-renders-nonce.md)'s content
policy alone.

## Context

HSTS is remembered by browsers, and a change to it reaches only the browsers that come back for it, so
its values are chosen once, on purpose. What the site sends today was read on 2026-11-30, at `54b0b35`:

| Response | `Strict-Transport-Security` |
|---|---|
| A document on dev, `https://dev.myvideogamelist.net/` | none |
| The API on dev, `/api/version` | `max-age=31536000; includeSubDomains`, from `UseHsts` (0033) |
| The holding page at the apex, `https://myvideogamelist.net/` | `max-age=31536000; includeSubDomains`, from its own response headers policy (0066 §6) |

So a document is the one kind of answer that carries none. Every page calls the API once its script runs,
`/api/auth/me` at least, so a browser running the page holds the policy for the host anyway; what goes
without it is a document read with no script, and the document itself until then.

The edge is where the other decisions about what a deployed response carries already are, and it can add
the header to every answer, cached or not, with no change to the server or to `entry.server.tsx`, the one
file every document passes through.

Four facts about CloudFront shaped how, each read on 2026-11-30:

- **A response headers policy costs nothing.** AWS's announcement of them: "There is no additional fee
  for using the CloudFront response headers policies." The flat-rate plans that arrived later offer
  custom response header rules only on their Business and Premium tiers, but dev's account has no
  flat-rate subscription at all (`aws pricing-plan-manager list-subscriptions`, empty), and production's
  application distribution does not exist yet. Production's account was not asked.
- **Its security headers are each set only where the policy names them.** The API reference's
  `ResponseHeadersPolicySecurityHeadersConfig` says of each that it "Determines whether CloudFront
  includes" that header, and none is required. A policy naming only HSTS names no
  `Content-Security-Policy`.
- **"Origin override" is per header.** On, CloudFront "ignores the header that it received from the
  origin" and sends the policy's; off, it keeps the origin's; and where the origin sent none it adds the
  policy's either way (*Understand response headers policies*).
- **It applies to what the cache serves.** CloudFront "modifies the headers in the responses that it
  serves from the cache" as well as those it fetches, and the headers go to the viewer's response only
  (*Add or remove HTTP headers in CloudFront responses with a policy*).

The guide does not say whether the policy reaches the answers CloudFront makes itself, such as the rate
rule's 429 or the redirect to HTTPS. Nothing here depends on it.

## Decision

### 1. The documents send exactly what the API sends: one host, one policy

`max-age=31536000; includeSubDomains`, a year and every name under the host, with no `preload`. A page
and the API it calls answer under one name, so the two halves of the site send that name the same
policy, whichever response a browser reads it from. The values are written once, in
`MyVideoGameList.Server/Security/StrictTransport.cs`, which `Program.cs` hands to `AddHsts` and which the
CDK app compiles too (`infra/src/Infra/Infra.csproj`), as it compiles `SessionLimits.cs` and
`TurnstilePlaceholder.cs`. The holding page reads the same constants; its template did not change.

### 2. The same in dev and in production, on purpose

The two could differ, and do not, because neither would gain by it:

- **Dev.** Its API already sends a year with `includeSubDomains` on `dev.myvideogamelist.net`, so a
  shorter or narrower value on the documents would be a second policy for the same host, not a smaller
  commitment. `includeSubDomains` there covers names under `dev.`, of which there are none.
- **Production.** At the apex, `includeSubDomains` binds `www.`, `dev.` and every name added later to
  answer over HTTPS with a valid certificate. 0066 §6 made that commitment from the holding page's first
  response, and each response renews it for a year, so production's documents keep it rather than make
  it. What it asks of a new name, an SES tracking domain included, is 0066 §6's.

A trial with a short `max-age` would have been the time to try one before the holding page sent a year.
That time has passed in both environments.

### 3. Preload stays off

As 0033 decided: the browsers' preload list is slow and awkward to leave, and asking to join it is the
domain owner's decision, not a default in a source file. `StrictTransport.Preload` is `false`, and it is
the one value here that a later record may change.

### 4. The edge adds HSTS, on every behaviour, and nothing else

`Edge.cs` makes one response headers policy, `mvgl-<env>-headers`, and the one helper every behaviour is
made by attaches it, so no behaviour can be added without it:

- **HSTS alone.** No other security header, no custom header, no CORS, no removal. Above all never
  `Content-Security-Policy`: a document's names the nonce its render drew, and a policy that set,
  rewrote or removed it would part the header from the body it was drawn for, so every page the edge
  served would run none of its scripts (0053 §2). `dev-check.mjs` holds a copy the edge served to its
  own policy (#437), which is the check that would see it.
- **Every behaviour, `/api/*` included, with origin override on.** On the documents it makes no
  difference, since the SSR server sends none. On the API it replaces the API's own header with the same
  one. So whatever this distribution answers, the policy in it is `StrictTransport`'s, even while an API
  image built before a change to the constants is still running.

### 5. The acceptance test checks it

`dev-check.mjs` reads the header on the ten documents it already fetches and on the 404, and holds every
one to the API's, which must be `max-age=31536000; includeSubDomains` without `preload`. It sends no request
more than before.

## Consequences

- **`App`'s template changes in both environments by one resource and one property.** Synthesised before
  and after, as CI does: an `AWS::CloudFront::ResponseHeadersPolicy` is added, and the distribution's
  default behaviour and its twelve others each gain its `ResponseHeadersPolicyId`. Nothing else in `App`
  moves but CDK's own metadata, and no other stack's template changes, the holding page's included.
- **Only a deploy proves it.** That CloudFront writes the header on documents, served from the cache as
  well as fetched, that it leaves the content policy alone, and that #437's check still passes with it in
  place: `dev-check.mjs` after `Deploy dev`, then after production's first `App`. Until dev is deployed with
  it, the new check fails there, as it should.
- **Withdrawing or lowering it is a change to `StrictTransport.cs`, deployed**, and reaches a browser only
  when it comes back; one that does not keeps what it was last sent for up to a year (0066 §6). `max-age=0`
  from the apex is the only full withdrawal.
- **One custom response headers policy more per account**, of a default quota of twenty: dev's first,
  production's second beside the holding page's, until that stack is destroyed.
- **`UseHsts` stays.** Deployed, the edge's header replaces it on every answer; it is what the API sends
  where no edge is in front of it, from the same constants.
