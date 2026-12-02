# 0114. Signing in with Discord: the framework's own OAuth handler at API v10, a verified address vouched for and never authoritative, and no mail its owner did not ask for

**Status:** Implemented. [#524](https://github.com/ChronosSF/myvideogamelist/issues/524), part of
[#111](https://github.com/ChronosSF/myvideogamelist/issues/111). Builds on
[0113](0113-signing-in-with-a-provider-links-only-what-it-proves.md): everything there holds for Discord, and this
records only what is Discord's own. Proved in a deployed environment only once the owner has registered Discord's
applications (the list is on #524) and set their pair.

## Context

Read on 2026-12-01, from Discord's documentation, its discovery document, its Developer Terms of Service and its
Developer Policy:

- **Endpoints.**
  - [The OAuth2 topic](https://docs.discord.com/developers/topics/oauth2) gives the authorization page as
    `https://discord.com/oauth2/authorize`. The discovery document's `/api/oauth2/authorize` redirects there.
  - The token endpoint takes form-encoded requests only, and a client's secret in the body or as HTTP Basic.
- **Versions.** [The reference](https://docs.discord.com/developers/reference) routes an unversioned `/api/` path
  to the default version, which its own table marks as v6, deprecated. v10 is the newest, and the docs' own
  examples call `/api/v10/oauth2/token` and `/api/v10/users/@me`.
- **The User-Agent.** "Clients using the HTTP API must provide a valid User Agent", in the form
  `DiscordBot ($url, $versionNumber)`, or may be blocked.
- **The user object.** [It](https://docs.discord.com/developers/resources/user) has:
  - `id`, a snowflake unique across Discord, so the same in every application;
  - `email`, given under the `email` scope, and absent or null for an account with none;
  - `verified`, whether that address has been verified.
- **Scopes.** Neither `identify` nor `email` is among the scopes marked for approved partners only.
- **The issuer.** [The change log](https://docs.discord.com/developers/change-log) of 14 October 2026 puts
  `iss=https://discord.com` on every redirect back (RFC 9207). The OAuth2 topic asks a site with more than one
  provider to refuse an answer whose issuer does not match.
- **PKCE.** The discovery document advertises S256, but
  [Discord's guide to account linking on the web](https://docs.discord.com/developers/discord-social-sdk/development-guides/account-linking-on-web)
  calls the web flow a confidential client that keeps its secret, and describes PKCE for public clients only. No
  page says how a challenge sent beside a secret is answered.
- **Redirects.** The same guide asks for an exact match, a trailing slash included, and HTTPS in production. No
  page says whether `https://localhost` is accepted.
- **The community package.** `AspNet.Security.OAuth.Discord` 10.1.0, read at its tag:
  - asks for `identify` alone, so no address;
  - calls the unversioned endpoints;
  - maps no `verified`, and sets no User-Agent;
  - is Apache-2.0, with acceptance of its licence required.
- **The Developer Terms of Service** (effective 8 July 2024):
  - §2d: credentials may not be embedded in open source projects.
  - §5a: a privacy policy, linked from the Developer Portal, that says what is collected and how to ask for its
    deletion.
  - §5b: no sharing, prompt deletion on request, and an easy way to ask.
  - §5c: encryption of the data at rest.
- **The Developer Policy.**
  - Rule 7: do not contact users outside Discord without their explicit permission, using data obtained through
    the API.
  - Rules 15 to 18: no use beyond the stated purpose, no profiling, nothing to data brokers or advertising, and
    no sale.
- **The Social SDK Terms** apply to APIs "designed to enable Discord's social integrations", and list Discord login
  among them. Whether a plain website sign-in is one is not defined.
- **[The brand page](https://discord.com/branding):**
  - the logo may be used in colour, black or white, unaltered;
  - nobody may copy Discord's look and feel, colour combinations included;
  - it offers no sign-in button for websites;
  - using the marks needs Discord's permission beyond what the page itself allows.

## Decision

### 1. The framework's generic OAuth handler, with five things of Discord's

`DiscordSignInHandler` is `OAuthHandler<OAuthOptions>`, the framework's own, with no package added:

- **The endpoints.** The authorization page the docs give, and the token and user endpoints at
  `/api/v10`.
- **The User-Agent.** `DiscordBot (https://myvideogamelist.net, 1.0)`, set after the framework's own
  post-configuration, which gives the back channel one of its own.
- **The user.** It asks `/users/@me` once the token is in hand, as Google's handler asks Google: the generic
  handler asks nothing after the token.
- **The issuer.** A code is refused before it is exchanged unless the answer names `https://discord.com` as its
  issuer, exactly. An answer with no code, such as a cancel, exchanges nothing, so it is held to the issuer only
  where it names one. With two providers, this stops one's code being presented at the other's callback.
- **No PKCE**, as Discord's web guide prescribes for a client that keeps a secret. The state and the correlation
  cookie bind the callback to the browser either way (0113 §9).

**Not the community package.** It asks for no address, so it would make no account. It calls a version Discord
marks deprecated, and maps no `verified`. Mending all three is most of what the handler here is, and leaves a
dependency and a licence to accept besides.

### 2. A verified address is vouched for, and never authoritative

- **Vouched only with `email` and `verified: true`.** An address Discord has not verified, and an account with
  none, is no address. Such a sign-in finds and makes nothing: the page offers sign-up with an address.
- **Never authoritative.** Discord is nobody's mail provider. So its address makes a new account, under a chosen
  name, or asks an existing account's password, and links nothing by itself, a Gmail address included.
- **The reset is the backstop**, as for Google (0113 §5). If Discord's verification was long ago and the address
  has changed hands, its owner today reclaims the account with a reset, which takes Discord off.

### 3. No mail to an address that came from Discord unless its owner asks

Rule 7 of the Developer Policy forbids contacting a person outside Discord without their explicit permission,
using what the API gave. An account made through Discord has the address Discord gave. So:

- **That address is mailed only about its account, and only on a request made on that account.** In practice
  that is the link that sets or resets the password.
- **Nothing is ever sent unprompted.** An account made through a provider gets no confirmation (0113 §4), and the
  site has no notices or newsletters.
- **The step that chooses a name says so before the account exists:** "We email this address only about your
  account, and only when you ask". Making the account under that sentence is the explicit permission rule 7 asks
  for.
- **One case is the owner's to weigh:** a reset requested by somebody else for that account. It sends that one
  email, as it does for every account: security mail about the account, to the account's own address.
- **Any later mail beyond this needs an opt-in**, for every account alike. The site does not record where an
  address came from, so no mail can be kept from Discord's addresses alone.

### 4. The site's own button, with Discord's symbol

Discord publishes no sign-in button for websites, and asks that nobody copy its look.

- **The button is the site's own outline**, in its own tokens: no Blurple fill and no Discord typeface.
- **Discord is its symbol, white**, as the brand page allows, and "Continue with Discord".
- **The symbol is Discord's file, unchanged**: Simple Icons' path, whose source is that brand page, filled white.
  It is carried as Google's G is (0113 §8), as an image file the colour lint does not read, rather than a token.
- **Not covered by anything published:** whether this use needs Discord's own approval. The brand page allows the
  logo in white, and the Brand Kit asks third parties to write for approval. That is the owner's to ask.

### 5. What is kept, and the terms that bear on it

- **Kept:** Discord's id for the account, in `AspNetUserLogins`, and the address, as the account's.
- **Not kept:** the access token or the refresh token (`SaveTokens` off, as for Google), and nothing else Discord
  sends, its username and avatar included.
- **§2d:** the secret lives in a SecureString parameter or a developer's user secrets, never in the repository.
- **§5a and §5b:** the privacy policy says what is kept and how to ask for its deletion (`#deleting-your-account`).
  Deleting the account deletes both, and taking Discord off in settings deletes the link.
- **§5c:** the database is encrypted at rest (`StorageEncrypted` in the Data stack), and so are the parameters.
- **Rules 15 to 18:** nothing goes to advertising or analytics, of which the site has none.

### 6. Keys and applications

- **The keys** are `/mvgl/<env>/sign-in/discord/client-id` and `discord/client-secret`, beside Google's and read the
  same way (0113 §7). Absent is off. Locally they are `Authentication:Discord:ClientId` and `ClientSecret`.
- **Two applications**, one for localhost and dev and one for production. Discord's ids are the same in every
  application, so a link made on dev survives the move to production
  ([0109](0109-devs-data-moves-to-production-as-a-dump-restored-before-its-first-migration.md)), and dev's secret
  never works on production.

### 7. Tested against a stand-in

- **`StandInDiscord`** answers the token exchange and `/users/@me` at v10. It refuses a body that is not
  form-encoded, a wrong client or redirect address, and an unknown code, and keeps every request's User-Agent.
- **The flows cover:**
  - a new account, keeping no token and mailing nothing;
  - an unverified address, and none;
  - a Gmail address that still asks for the password;
  - an account that signs in with Google only;
  - a missing, foreign or misspelt issuer, refused before any exchange;
  - a cancel, and a refused exchange;
  - the User-Agent on every request.
- **Unit tests** cover what Discord's answer proves and its registration. The browser smoke test is Google's,
  over the same path.

## Rejected

- **The community package.** See §1.
- **Unversioned endpoints.** They reach a version Discord marks deprecated.
- **PKCE beside the secret.** Discord does not describe it for a confidential client, and it could not be tried
  without an application.
- **A Blurple button.** It copies Discord's look, which its brand page asks nobody to do.
- **Discord's address as authoritative, or confirming it by a link of ours.** Discord is not the address's mail
  provider. A link of ours would mail an address Discord gave without being asked.

## Consequences

- **The owner's steps:** the two applications and the portal's fields, as listed on #524. Then the pair under
  `/mvgl/<env>/sign-in/discord/`, and a restart (`infra/README.md`).
- **Not verified without a real application:**
  - whether Discord accepts an `https://localhost` redirect;
  - whether it accepts this User-Agent, and names its issuer on a cancel;
  - whether an account with no address answers `email: null` or leaves it out (both are handled);
  - any cap on the authorisations an unverified application may take, or a rate limit on the token endpoint;
  - whether the Social SDK Terms reach a plain website sign-in;
  - whether the button's use of the symbol needs Discord's approval.
- **The step for an account that signs in another way** (0113 §3) is now reached: an account made through Google
  is sent there by Discord, and the other way round.
