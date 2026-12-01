# 0113. Signing in with a provider links only what the provider proves, makes an account only under a chosen name, and keeps the provider's id and nothing else

**Status:** Implemented for Google ([#427](https://github.com/ChronosSF/myvideogamelist/issues/427)) and for
Facebook ([#428](https://github.com/ChronosSF/myvideogamelist/issues/428)), parts of
[#111](https://github.com/ChronosSF/myvideogamelist/issues/111). Proved in a deployed environment only once the
owner has registered each provider's app and set its pair (`infra/README.md`, "Signing in with Google and
Facebook"). Answers the last consequence of [0033](0033-what-the-api-refuses.md) for signing in
with a provider. Extends [0089](0089-an-account-signs-in-once-its-address-is-confirmed.md): an account made
through a provider is confirmed by it. Extends [0095](0095-start-over-empties-the-library-and-keeps-the-account.md)
§1 and [0024](0024-the-ownership-contract.md) §7 to an account with no password. Reads its keys unlike
[0102](0102-a-deployed-admin-is-a-hand-set-parameter-the-task-reads.md), for the reason §7 gives.

## Context

- **What existed.** `Program.cs` called `AddGoogle` and `AddFacebook` when their keys were configured. Nothing
  was behind them: no challenge, no callback, no button, no decision about what a provider's answer may do.
- **Only `/api/*` reaches the API** through the distribution and the balancer
  ([0044](0044-what-the-deployment-walkthrough-settled.md)). The framework's own callback, `/signin-google`,
  would land on the SSR server.
- **The framework builds the redirect address from the request.** Read at the tag this repository pins
  (v10.0.15): `AuthenticationHandler.BuildRedirectUri` is the request's scheme, host and path base, and it is
  not virtual. `OAuthHandler` calls it twice, for the challenge and again for the code's exchange, and the
  provider refuses the exchange unless the two match. Behind the edge it would be right, since CloudFront
  forwards the viewer's `Host` to `/api/*`. On a developer machine it is not: the dev server forwards `/api` to
  the API over plain HTTP, so it would start `http://localhost:58546`.
- **What Google's handler does by default**, read at the same tag. It asks for `openid`, `profile` and `email`,
  calls `https://www.googleapis.com/oauth2/v3/userinfo` and uses PKCE. It maps `sub`, `email` and the person's
  names into claims, and not `email_verified`. A failure at the provider, `access_denied` included, ends as an
  exception unless an event handles it, so as a 500. The correlation cookie is `SameSite=None` and `Secure`.
- **What Google says of its answer**, read on 2026-12-01:
  - [Its OpenID Connect guide](https://developers.google.com/identity/openid-connect/openid-connect): `sub` is
    "unique among all Google Accounts and never reused". The address "could change over time", and `hd` names a
    Workspace or Cloud organisation's domain.
  - [Its guide to verifying an ID token](https://developers.google.com/identity/gsi/web/guides/verify-google-id-token):
    Google is authoritative for an address ending `@gmail.com`, and for one with `email_verified` and `hd`. For
    any other address it is not: `email_verified` may date from the account's creation, and "ownership of the
    third party email account may have since changed".
  - [Its OpenID Connect reference](https://developers.google.com/identity/openid-connect/reference) documents
    the userinfo endpoint `https://openidconnect.googleapis.com/v1/userinfo` and its `email_verified`. No Google
    page read names the v3 address the handler calls.
- **What Facebook's handler does by default**, at the same tag: it asks for `email`, calls the Graph API at
  v22.0 for `name`, `email`, `first_name` and `last_name`, and signs each call with `appsecret_proof`. Meta
  [supports v22.0](https://developers.facebook.com/docs/graph-api/changelog) until 20 May 2027.
- **What Meta says of its answer**, read on 2026-12-01. Its
  [User reference](https://developers.facebook.com/docs/graph-api/reference/user) says the `email` field is not
  returned "if no valid email address is available". It promises nothing about the address having been
  confirmed, and the field that said so, `verified`, is deprecated. The id is per app.
- **What Identity does**, at the same tag:
  - `SignInManager.GetExternalLoginInfoAsync` reads the provider's answer from the external cookie, which
    `AddIdentity` gives five minutes.
  - `AddLoginAsync` leaves the security stamp alone, and `RemoveLoginAsync` changes it.
  - `ResetPasswordAsync` sets a password whether or not the account had one.
- **Anybody can make an account with anybody's address.** It stays unconfirmed, and cannot sign in, until the
  address's owner follows its link (0089). Its password is the one whoever made it chose.
- **An account made through a provider has no password**, and deleting an account and starting over both ask
  for one (0024 §7, 0095 §1).
- **Sign-up asks Turnstile** because it mails an address a stranger typed
  ([0092](0092-sign-up-asks-cloudflare-whether-a-person-sent-it-before-anything-else.md) §1).
- **Costs follow revenue.** A Secrets Manager secret is $0.40 a month. A standard Parameter Store parameter is
  free.

## Decision

### 1. The addresses: a start, a callback under `/api/`, an end, and a page

- **`GET /api/auth/providers`** lists the providers this deployment offers, as `{ id, name }`. The dialogs draw
  a button for each, and none where the list is empty. From the API, as Turnstile's site key is (0092 §4),
  because one build serves every environment.
- **`GET /api/auth/external/{provider}?returnUrl=…&remember=…`** sends the browser to the provider.
- **The callback is `/api/auth/signin-{provider}`**, under `/api/` so that it reaches the API through the edge.
  The framework's handler answers it, keeps the provider's answer in Identity's external cookie, and sends the
  browser on to the next address.
- **`GET /api/auth/external/done`** decides what the answer leads to (§3). It ends in a session and the page
  the reader started from, or on `/continue-sign-in`, which asks what it needs.
- **The page reads its step from `GET /api/auth/external/pending`**, never stored, so a reload shows what is true
  at the reload. Each decision the reader makes is a `POST`: `/external/account` with a name (§4), and
  `/external/link` with a password (§3). `DELETE /external/pending` forgets the answer.
- **A failure ends on the page with a word after its `#`**: `cancelled`, `unavailable`, `failed`, `expired` or
  `not-offered`. It goes after the `#` as a confirmation's token does (0089 §2), so the edge and every log see the
  bare path. The provider's refusals, a reader pressing Cancel there, and a callback that cannot be trusted all
  go there, through the handler's events, instead of the framework's 500.
- **Where the reader lands is a path on this site** (`LocalReturn`), or the home page. Never another host, and
  never `/api/` or the page that finishes a sign-in. A backslash anywhere is refused, because a browser reads
  `/\host` as `//host`.

### 2. What a provider's answer proves of its address

Each provider says what its own answer proves, in two claims of ours. A provider **vouches** for an address it
says was verified. It is **authoritative** when it is also the address's mail provider, so its sign-in proves
control of the inbox now, which is what a confirmation link and a reset link prove. Everything after the
provider's registration decides over those two claims and nothing else.

For Google:

- **Vouched** when `email_verified` is true.
- **Authoritative** as well for an `@gmail.com` address, or one carrying `hd`, which is Google's own rule.
- **The answer comes from the userinfo endpoint Google documents.** It is read from the JSON, not from the
  handler's claim mapping, which carries a value as text and says nothing of a field that is absent or false.
  The string `"true"` counts too: Google's own sample ID token writes it so.

For Facebook:

- **Vouched whenever it gives an address**, and never authoritative: Facebook is nobody's mail provider. So an
  address from Facebook makes a new account, or asks an existing account's password, and links nothing by
  itself.
- **Meta does not promise the address was confirmed.** If it was not its holder's, the reset that reclaims it
  takes Facebook off with every other way in (§5). That is the same backstop as for a Google address Google
  verified long ago.

For both:

- **`profile` is not asked for.** A username is chosen, never derived
  ([0027](0027-usernames-and-public-profiles.md)), and a picture is an address its owner gives
  ([0056](0056-an-avatar-is-an-address-on-a-short-list-of-hosts.md)). Google's scopes are `openid` and
  `email`. Facebook's permission is `email`, and the only field asked of the Graph API is `email`: the handler's
  default adds the person's names. Meta grants `public_profile` whatever is asked, and its consent screen says
  so, but nothing of it is fetched.

### 3. What an answer may do

| The answer, and the accounts | What happens |
|---|---|
| An account is linked to this provider's account | Signed in, whatever the provider now says of the address |
| No link, and the address is not vouched for | Nothing: no account is found or made by it |
| No link, and no account has the vouched address | A new account, once a name is chosen (§4) |
| An account has the address and never confirmed it | Nothing is linked or confirmed. The page offers the reset link |
| The account with the address is linked to another account of this provider | Refused: one of each provider per account |
| A confirmed account has the address, and the provider is authoritative | Linked, and signed in |
| A confirmed account has the address, and the provider only vouches | Its password links it. With no password, it signs in another way |

- **Linking by an authoritative address grants nothing new.** Whoever holds the inbox can already reset the
  password and get in.
- **Linking by a merely vouched address asks for the account's password.** A provider that verified the address
  only once may be answering for somebody who no longer holds it. The password counts towards the lockout and a
  locked account is answered as a wrong password is, exactly as at sign-in (0033 §1), under the sign-in's rate
  limit.
- **An unconfirmed account is never linked to, or confirmed by, a provider.** Somebody who registered the
  address and chose its password never proved the address. Linking would hand them a share of the owner's
  account, and confirming it would let their password in. The reset link is how the owner claims it: it proves
  the inbox, replaces the password, confirms the address and ends every session
  ([0090](0090-a-password-reset-works-once-for-an-hour-and-ends-every-session.md)). After that, the provider
  links as usual.
- **A link outlives the address, but not a password reset.** `sub` is the provider's id for the person, which
  Google never reuses, so a linked account signs in on it alone. A reset, though, takes every link off (§5).
  Without that, someone whose Google account still vouches for an address they no longer hold could make an
  account with it, and keep signing in through Google after the address's owner reclaims it.
- **Every step reads the answer and the accounts again** and decides again (`ExternalSignInRules`). The page
  never says which step it is on. A name chosen for an address that an account took meanwhile makes nothing,
  and the 409 says what the reader is asked now.

### 4. A new account still chooses its name

The page asks for a username, which `UserNameClaimService.RegisterWithLoginAsync` claims, refused in
registration's words.

- **One transaction.** The account and its link are written together or not at all. An account with no
  password and no link is one nobody can sign in to, and it would hold a name and an address nobody else could
  claim.
- **Private**, as every new account is ([0027](0027-usernames-and-public-profiles.md) §5).
- **Confirmed by the provider and mailed nothing.** The provider vouched for the address, and there is no link
  to wait for.
- **No Turnstile.** It is on sign-up because sign-up mails an address a stranger typed (0092 §1). This mails
  nothing, and each such sign-up costs a provider account behind that provider's own checks.

### 5. An account with no password

- **Delete account and Start over answer 409 with `noPassword`** before anything is counted: there is no
  password to guess. The dialog offers the reset link instead, whose email says "set a password" to an account
  with none. Setting one signs the account out everywhere, as a reset does, and the act then asks for that
  password like any other account's.
- **Not the session alone.** Anybody holding the cookie could then delete the account. **Not a fresh sign-in
  with the provider** either: that would be a second confirmation to keep in step with this one. The reset proves
  what account recovery proves, and it already exists.
- **No form sets a password**, for the same reason. `GET /api/user/sign-in` says whether the account has one and
  which providers are linked, and `DELETE /api/user/sign-in/{provider}` takes one off. It is refused where the
  provider is the only way in. Identity changes the stamp as it unlinks, so this session is renewed, as a
  rename's is.
- **A password reset takes every provider off.** The inbox is what owns an account
  (0090), and a link is another way in that the reset's owner may not share. A provider that is the address's
  own mail provider links again at its next sign-in; any other asks for the password just set. Setting a
  password on an account with none is a reset too, so it takes its provider off the same way: a Gmail address
  links again without a word, any other asks once.
- **The lockout guards the password and nothing else.** A provider's sign-in guesses no password, so a locked
  account still signs in through a provider linked to it, and the failures stand.

### 6. What is kept

- **The provider and its id for the person's account**, in Identity's `AspNetUserLogins`, deleted with the
  account by its cascade. Nothing else of the answer is kept, and no token: `SaveTokens` is off. The site asks
  the provider one question, as the reader signs in, and never calls it again.
- **The account's export lists them**, as `linkedSignIns`. An import never brings one back, since a link is
  proved by signing in, not by a file.
- **The privacy policy** says what Google and Facebook send and what is kept, and names the two cookies a
  sign-in adds for a few minutes. It now has `#deleting-your-account`, the deletion instructions Meta's app settings ask for.

### 7. The keys: free parameters the API reads itself

- **Where they live.** SecureString parameters under `/mvgl/<env>/sign-in`: `google/client-id` and
  `google/client-secret`, and Facebook's `app-id` and `app-secret`. The API reads them as it starts
  (`SignInParameters`), from the path the App stack gives it, and the task role may read that path and nothing
  more. They are standard parameters under the account's default `aws/ssm` key, which costs nothing.
- **No KMS grant.** The key ring is kept the same way ([0043](0043-where-the-key-ring-lives.md)), and its task
  role has read it with `ssm:GetParametersByPath` alone since that record.
- **Absent is off.** A path with nothing under it is a deployment that offers no provider, so nothing has to exist
  before a deploy, and the migration task, which names no path, reads nothing.
- **Misconfigured does not start.** A path that cannot be read, a name under it the API does not read, and half a
  pair each stop the host. Otherwise a deployment meant to offer the provider would start without it, with a
  clean log. `none` reads as unset, as the admin parameter's does.
- **Locally**, user secrets: `Authentication:Google:ClientId` and `ClientSecret`, and
  `Authentication:Facebook:AppId` and `AppSecret`.
- **The redirect address is `Email:SiteUrl`'s origin and the callback path.** Every deployment already states
  that origin, never takes it from a request's host (0089 §2), and the browser harnesses set it to the origin
  they open. Two overrides on each provider's handler put it in place of the request's in both places.
- **The external cookie lives fifteen minutes.** Identity's five can run out while somebody thinks of a name. It is
  HttpOnly, `Secure` and `Lax`, as the session cookie is, and is forgotten as soon as the sign-in finishes.
- **Each call to the provider has ten seconds**, rather than the framework's minute, which is also the edge's
  read timeout.

### 8. The buttons, in the provider's colours

- **Each button is a link**, since the provider's page takes the whole tab. It draws nothing until the API names
  the provider, and nothing at all where none is offered.
- **The colours are Google's dark theme**, from its
  [branding guidelines](https://developers.google.com/identity/branding-guidelines). They are tokens of their own
  in `theme.css`, the same in every palette, as the brand's are, and never worked out from the reader's palette.
- **The "G" is Google's file, unchanged.** It is drawn as an image that says nothing of its own. The colour lint
  reads scripts and stylesheets, and the mark is neither: it is Google's artwork, whose colours the guidelines
  forbid changing, not a colour of ours.
- **The G sits on the dark fill, as Google's own dark samples draw it.** The guidelines' text asks for a white
  background behind it, and their samples have none, so this follows the samples.
- **The words are the site's own typeface.** The guidelines name Google Sans, which the site does not serve.
- **Facebook's button is Meta's blue with its white "f"**, from the
  [Facebook Login guidelines](https://developers.facebook.com/docs/facebook-login/userexperience). They list
  `#1877F2` among Facebook's blue values (the same page also says `5890FF`, and Meta's logo page gives none),
  and ask for the approved "f" before the words. The white mark with the letter cut out is the one Meta's brand
  page names for a Facebook-blue ground.
- **A dialog taller than the screen scrolls from its top.** With two providers' buttons over its form,
  sign-up's no longer fits a phone, and its centred overlay cut its top off.

### 9. What each request admits

- **The start and the end are `GET`s**, because a browser reaches both by navigating, so neither is under the
  write guard. That is safe:
  - **A page elsewhere** that sends somebody's browser to the start can only begin that person's own sign-in.
  - **The callback is bound to the browser that began it**, by the framework's state, PKCE and correlation
    cookie.
  - **The end on its own** signs in an account already linked, or links one whose address the provider proves.
    Either way it is the person the provider vouches for, into their own account.
- **Neither `GET` is rate-limited.** A page anywhere could send a browser to one, so each would spend that
  visitor's budget, which is why the write guard runs before the limiter (0033 §3).
- **The two `POST`s share the sign-in's limit**, `AuthWrites`. The password's because it guesses one; the
  name's because registration's does.
- **`mvgl_signed_in`** follows the session through the cookie's own events, as it does for every way in
  ([0074](0074-the-home-page-is-kept-twice-by-a-flag-that-names-nobody.md)).
- **A reset ends a session made through a provider** as it ends any other (`AccountSessions`).
- **No log line holds an address or a provider's id.** A line names the provider, the step and the account's id,
  and the integration suite reads every line a flow writes to show it.

### 10. Tested against stand-ins

- **The integration suite** runs the framework's own Google handler, with its state, PKCE and correlation cookie,
  against `StandInGoogle`. That stand-in answers the token exchange and userinfo and checks the client, the
  redirect address and the code verifier as Google would. Every row of §3, the failures, the return address,
  §5, the export and the logs are tested over PostgreSQL. Facebook's handler runs the same way against
  `StandInFacebook`, which checks the app secret proof and answers only the fields asked for.
  `ExternalSignInRules`, `LocalReturn`, what each provider's answer proves and the keys' reading are
  unit-tested.
- **The browser smoke test** signs up with Google end to end, through a stand-in for all three of Google's
  addresses beside IGDB's. The API accepts those addresses in Development only, and only on a loopback address,
  as it accepts Turnstile's siteverify (0092 §5).

## Rejected

- **Linking by any verified address.** It trusts a provider for an inbox it verified once (§3).
- **Linking to, or confirming, an unconfirmed account.** It hands a share of the account to whoever chose its
  password (§3).
- **Turnstile on a provider's sign-up.** It mails nothing (§4).
- **A username from the provider's name.** Chosen, never derived (0027).
- **The redirect address from the request, or from `X-Forwarded-Host`.** It is wrong on a developer machine, and
  0033 §4 keeps the forwarded host ignored.
- **The keys as ECS secrets**, as the admin's id is. A parameter ECS hands over must exist, or the task does not
  start, and a SecureString cannot be a template parameter, so no deploy-time check could look for it. A
  provider's keys are optional, and the admin's id is not.
- **Secrets Manager.** $0.40 a month for each environment's pair, for nothing the free parameters lack.
- **One Tap, or any provider script.** The document policy admits no third-party script but Turnstile's (0092
  §6), and the redirect flow needs none.
- **A fresh provider sign-in to confirm a deletion, and a form that sets a password.** See §5.

## Consequences

- **The owner's steps**, before a provider is offered anywhere:
  - register the Google client: the list is on [#111](https://github.com/ChronosSF/myvideogamelist/issues/111);
  - set the pair under `/mvgl/<env>/sign-in`, then restart the API (`infra/README.md`);
  - locally, set the user secrets.

  Nothing else is deployed by hand. The release that first reads the path is an ordinary run of Deploy dev.
- **Not verified without real keys:**
  - the live shape of Google's userinfo, whether its `email_verified` is a boolean and whether it carries `hd`;
  - the consent screen;
  - the browser's cookies on a real cross-site return from `accounts.google.com`;
  - the redirect address registered at Google meeting the one the API sends.

  A userinfo without `hd` would make a Workspace address ask for the password rather than link: the safe side.
- **A reset now does one thing more** than 0090 says: it takes every provider off, in one transaction with the
  reset's own write. That write locks the account's row until the commit, so nothing lands between them. A
  removal refused anyway rolls the reset back, which answers as the race it is, a 409 to try again, with the link
  still working. A reset that left a link standing would undo the one thing it takes the links off for.
- **Not built:**
  - linking a provider from settings while signed in, to an account whose address differs;
  - changing a password, which no account could do before either.

  Both are on [#523](https://github.com/ChronosSF/myvideogamelist/issues/523), with what only the real apps can
  verify.
- **Facebook said what its answer proves in its own registration, and nothing after it changed.** Meta's ids
  are per app, so dev and production share one app. Otherwise links made during the trial would not survive the
  move to production ([0109](0109-devs-data-moves-to-production-as-a-dump-restored-before-its-first-migration.md)).
- **Not verified for Facebook without its app:**
  - whether Meta returns an address it has not confirmed;
  - whether `email` and `public_profile` need Business Verification for Advanced Access, which Meta's pages
    contradict each other on;
  - whether a `localhost` redirect works for an app in development mode, which only a 2018 Meta post says.
- **The handler's Graph API version is the framework's.** v22.0 lapses on 20 May 2027. A framework release
  should have moved it by then. If not, the Facebook registration sets the three endpoints to a later version in
  code: their configuration keys move a provider only to a stand-in, in Development.
