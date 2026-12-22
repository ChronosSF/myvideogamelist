# MyVideoGameList

A video game tracker. ASP.NET Core 10 REST API plus a React 19 front end that is
server-rendered with React Router 8 in framework mode.

## Running locally

**A database container, then two processes in two terminals.** ASP.NET serves the API only —
it does not serve the front end.

```bash
# Once, and whenever it is not already running — local PostgreSQL
docker compose up -d --wait

# Terminal 1 — the API (applies migrations on startup, in Development only)
cd MyVideoGameList.Server && dotnet run

# Terminal 2 — the SSR front end (this is the URL you open)
cd myvideogamelist.client && npm run dev
```

The database runs in Docker so local matches production; the app itself is deliberately not
containerised, because that would cost hot reload on both sides. Credentials for the local
container are committed in `compose.yaml` and `appsettings.Development.json` on purpose, so a
fresh checkout runs with no setup — they reach nothing beyond this machine. The browser smoke test's
and the Lighthouse audit's configs and CI jobs carry the same pair, for the same reason.

Open `https://localhost:58546`.

**Never use `npm start` for local work.** It serves the production build, which has no
`/api` proxy: pages render, but every client-side request 404s. See
`docs/decisions/0003-two-process-deployment.md`. The browser smoke test, `npm run e2e`, serves that
build behind a stand-in that does route `/api` (ADR 0060).

## Commands

| Command | Notes |
|---|---|
| `npm run dev` | Dev server: SSR plus the `/api` proxy to ASP.NET |
| `npm run lint` | ESLint, then `scripts/check-colours.mjs`: every colour is a token, and `scripts/check-class-names.mjs`: no Tailwind class written straight before a `${…}`, which hides it from the build |
| `npm run typecheck` | `react-router typegen && tsc -b` — use this, never bare `tsc` |
| `npm run test` | Vitest, jsdom + Testing Library. `npm run test:watch` to iterate |
| `npm run visual` | Before-and-after screenshots of the pages, compared pixel by pixel, for a change meant to look the same. Needs two dev servers and a local test account, whose email and password it reads from the shell or from `visual/.env` (ignored by git); `visual/playwright.config.ts` says how. Not run by CI |
| `npm run e2e` | The browser smoke test, over the production shape: sign up, add a game to a list, reload, it is still there; and beside it, a forgotten password reset from its email and signed in with (ADR 0090), and a sign-up with Google that chooses its name (ADR 0113). Builds the front end and serves it with `server/index.ts`, as the image does, beside the API under `dotnet run`, with a stand-in in front that routes `/api/*` to the API as the balancer does, and one for IGDB behind, so it needs no IGDB credentials, and stand-ins for Cloudflare's Turnstile script in the browser and its siteverify beside IGDB's (ADR 0092), and for Google's three addresses there too (ADR 0113), so a run reaches no third party. Needs PostgreSQL up, ports 5180–5183 free, and once, `npx playwright install chromium`. Keeps a database of its own on the compose server, `mvgl_e2e`, never `myvideogamelist`, created on the first run; `E2E_CONNECTION_STRING` points it elsewhere. Run by CI. See ADR 0060 |
| `npm run lighthouse` | Lighthouse CI on five pages of the `npm run e2e` shape, on a phone and a desktop, then axe-core on the same pages. Fails on an accessibility, best-practices or SEO score, or a count of console errors, that leaves `lighthouse/budgets.ts`'s baseline, on layout shift over 0.02 or script or page weight over budget, and on an axe rule or contrast pair a page did not already break; performance warns. Needs PostgreSQL up, ports 5190–5193 free, IGDB's image host reachable and, once, `npx playwright install chromium`. Keeps `mvgl_lighthouse` (or `LIGHTHOUSE_CONNECTION_STRING`); reports in `lighthouse/reports/`. Run by CI. See ADR 0068 |
| `npm run build` | Production build |
| `npm run audit` | `npm audit` over the lock file, devDependencies included, with no install: high and critical fail, lower ones are printed. `npm run audit:lighthouse` does the same over Lighthouse CI's lock file, `npm run audit:infra` over the CDK CLI's, which Deploy dev runs (#339), and CI's Dependency audit job runs all three. `scripts/audit.mjs` holds a list of accepted advisories for each, every entry with its reason and a date: the client's for want of any fix, Lighthouse CI's for want of one its dependents' ranges allow (ADR 0068 §9). See ADR 0061 |
| `dotnet test MyVideoGameList.Server.Tests/MyVideoGameList.Server.Tests.csproj` | Server unit tests |
| `dotnet test MyVideoGameList.Server.IntegrationTests/MyVideoGameList.Server.IntegrationTests.csproj` | The API over a real PostgreSQL, for what InMemory cannot do: auth and the lists end to end, the cascades, the retention sweep, the cache refresh's lock and commit, and the export's snapshot. Needs Docker running; starts and removes a container of its own, never `mvgl-postgres`. About fifteen seconds once built. See ADR 0057 |
| `dotnet format MyVideoGameList.slnx` | Formats the C# as `.editorconfig` says. With `--verify-no-changes` it is CI's check, in the Server job; `dotnet format infra/src/Infra/Infra.csproj` is the CDK app's |
| `dotnet restore MyVideoGameList.slnx -warnaserror:NU1900,NU1901,NU1902,NU1903,NU1904` | CI's NuGet audit: a known vulnerability in any package, transitive ones included, fails it, where any build only warns. The same for `infra/src/Infra/Infra.csproj`. A suppression, for an advisory nothing fixes, goes in `Directory.Build.props`. See ADR 0061 |
| `docker run --rm --network none -v "${PWD}:/repo:ro" ghcr.io/gitleaks/gitleaks:v8.30.1 git /repo --config /repo/.gitleaks.toml --log-opts="HEAD --diff-merges=first-parent" --ignore-gitleaks-allow --redact --verbose` | CI's secret scan, over every commit `HEAD` reaches, from the root of a clone, in bash or PowerShell; in Git Bash put `MSYS_NO_PATHCONV=1` in front. Not from a worktree, whose `.git` points outside the mount: there it says "0 commits scanned", which is a scan that read nothing. `.gitleaks.toml` says what it allows, and why |
| `dotnet ef migrations add <Name>` | From `MyVideoGameList.Server/` |
| `dotnet ef database update` | Applies migrations by hand; only needed outside Development |
| `docker compose up -d --wait` | Local PostgreSQL. `--wait` blocks until it accepts connections |
| `docker compose down` | Stops it, keeping data. **`down -v` destroys the data volume** |
| `node scripts/seed-demo-history.mjs --email <account>` | Months of demo tracking history, so the profile stats have something to show. Prints SQL — pipe it to psql. `--email` is mandatory and **replaces that account's lists**, so use a `@test.local` one |
| `node scripts/dev-env.mjs status\|park\|resume` | The AWS dev environment, through the signed-in `mvgl-dev` profile: `park` destroys the edge's alarms and the App stack (the distribution with it), stops the database, destroys the web ACL's stack and gates the pipeline off; `resume` is the reverse at the newest pushed tag, migrating the database at that tag first, since a parked environment skips the pipeline's migrations, and proving the site answers, through the door where it has one. Every deploy is `--exclusively`, so the Data stack is never touched by accident. With `--env prod`, `resume` is how production's application stack is first made, and `park` refuses. See ADR 0044, 0046, 0103, 0110 |
| `node scripts/dev-check.mjs` | The dev environment's acceptance test, through the distribution. Run it after any stack change and after every resume; with `MVGL_DEV_BASIC_AUTH` set to the basic-auth pair it checks everything, without it only the door, and of a site deployed open (ADR 0101) everything with no pair; with the `mvgl-dev` profile signed in, also that the web ACL is on the distribution (ADR 0098) and that the edge certificate's validation records are in public DNS, which its renewal needs (ADR 0103). `--env prod` is production's, which expects an indexable site and `www` redirected (ADR 0103) |
| `node scripts/move-data.mjs rehearse\|dump\|restore\|clean` | Dev's accounts and lists into production's database at launch: a dump by a task in dev's VPC, through a bucket in production's account, restored by a task in production's into its empty database. `rehearse` runs it all inside dev's account, into a stand-in it makes, and removes everything the same hour; `dump`, `restore` and `clean` are the day's, in `infra/README.md`'s order. Reads dev's database only, in a session that cannot write, and never prints a row. See ADR 0109 |

Health endpoints: `/healthz` (liveness, no dependency checks) and `/readyz` (database and
IGDB reachability). A degraded IGDB returns 200, not 503 — browsing breaks but stored lists
still work, so the instance should stay in rotation. Which commit is running: `/api/version` on the
API and `/version` on the SSR server, each `{ sha, builtAt }`, `unknown` locally (ADR 0059). What
says a deployed site is failing: five alarms and a rule in the `App` stack, emailed through the
hand-deployed `Alerts` stack to the address in the `/mvgl/<env>/alarm-email` parameter, which the
repository never holds, and two on the edge in `us-east-1`, which `EdgeAlarms` and `EdgeAlerts` keep there
(ADR 0110); `App`'s IGDB failure alarm counts the API's Information line per IGDB call
(`Observability/IgdbCallLog.cs`, ADR 0080, `infra/README.md`).

## Layout

```
MyVideoGameList.Server/         ASP.NET Core 10 API
  Controllers/  Services/  Models/  DTOs/  Data/  HealthChecks/
  Security/                     Rate limits, forwarded headers, security headers, the write guard, the admin policy
  Errors/                       What each kind of failure leaves as
  Observability/                The trace id, the request log, the IGDB call line, the JSON console, /api/version
MyVideoGameList.Server.Tests/   xUnit tests
MyVideoGameList.Server.IntegrationTests/  The API over PostgreSQL in a container, for what InMemory cannot do
myvideogamelist.client/
  src/root.tsx                  HTML document, providers, global ErrorBoundary
  src/entry.server.tsx          Owned, not generated. Where every document response gets its headers
  src/routes.ts                 Route table. `/u/:publicId/:userName?` is the one public per-person page;
                                a published custom list is `/list/:listId/:listName?` (ADR 0117)
  src/pages/                    Route modules (default export + optional loader/meta)
  src/resources/                Resource routes: robots.txt, the sitemaps and /version. A loader, no component
  src/lib/                      apiUrl(), useHydrated(), pageMeta(); loaderFetch() in trace.server.ts
  server/                       The SSR server the image runs, `node server/index.ts`: react-router-serve's
                                app with a keep-alive longer than the balancer's (ADR 0093)
  e2e/                          The browser smoke test, and its stand-ins for the edge and for IGDB
  lighthouse/                   The Lighthouse audit on the same harness: its pages, budgets and package
  share/                        The default share image's source, drawn into src/assets/share.png by
                                `node share/render.mjs` in the palette's own tokens; look before committing
holding/                        The static page at myvideogamelist.net until production takes the domain:
                                site/ is what is served, share/ draws its share image (ADR 0066)
docs/decisions/                 Architecture decision records
docs/data-model-plan.md         The tables not built yet, and the two constraints every table answers to
scripts/                        Dev-only tools. The seeding tools print SQL to stdout and never open
                                a database connection — piping to psql stays a deliberate act.
                                dev-env.mjs and move-data.mjs are the exceptions: they act on AWS,
                                through a signed-in CLI profile, and print every command before
                                running it. changelog.mjs is the deploy's: it posts what a release
                                brought players to Discord (ADR 0115)
ROADMAP.md                      Not the plan any more: where it lives (GitHub issues), and the old IDs' map
.editorconfig  Directory.Build.props  .gitleaks.toml
                                The house style, NuGet's audit, and what the secret scan allows (ADR 0061)
```

## Things that will bite you

- **Migrations auto-apply in Development only.** Everywhere else they are a deliberate
  deployment step, because several ECS tasks booting at once would race each other through the
  same migration. A deployed instance will start against an un-migrated database and fail on
  first query rather than silently migrating. Deployed, that step is the migration task the
  `Deploy dev` workflow runs before the application stack, from the bundle baked into the API
  image; a non-zero exit stops the release. **It waits five seconds for a lock and then gives up**
  (`lock_timeout` on its connection string), because the old revision is still serving and every
  reader of a table queues behind a DDL waiting for that table. So a release failed with `55P03` is
  re-run, not debugged. And **no API session may sit idle in a transaction for a minute**:
  PostgreSQL ends it (`idle_in_transaction_session_timeout`, set in `Program.cs`, so locally too).
  The cache refresh's fifteen seconds across IGDB is the one idle stretch designed in. Never await
  anything unbounded inside a transaction. Both limits are `Data/SessionLimits.cs`, which the CDK
  app compiles too, so it may use nothing past the base class library. See `docs/decisions/0079-*`.

- **Dev deploys only when `Deploy dev` is run by hand, and only when the environment is awake.** A
  merge to master builds and deploys nothing; a run builds master's head as it starts and deploys that
  (ADR 0099). `DEV_DEPLOY_ENABLED` on the `dev` GitHub environment is the gate, set by
  `scripts/dev-env.mjs park` and `resume` and by nothing else: deploying the application stack
  recreates it if it was destroyed, so a run dispatched while parked would silently un-park the
  environment and start the balancer billing again. Parked, a run builds master's images and stops, so
  run one before `resume`, which deploys the newest tag in ECR. Every deploy of `Migrate` or `App`, in the
  workflow and in the script, is `--exclusively`, so that the long-lived `Data` stack is never
  redeployed as a dependency by something that only meant to deploy a release. The balancer admits
  CloudFront's prefix list and nothing else, and its listener answers only the distribution that
  sends the origin-verify header; the site is behind basic auth at the edge, with three public
  aggregate endpoints exempt, **except where `Site.BehindBasicAuth` is false, which it is for dev while the
  trial runs**: no behaviour then names the function, the App stack's `BasicAuth` output says which was
  deployed, and the smoke test, `resume` and `dev-check` read that rather than assume (ADR 0101). See `docs/decisions/0044-*`, `0046-*` and `infra/README.md`.
  **The distribution's web ACL is `Mvgl-<env>-Waf`, in `us-east-1`, which the pipeline never deploys**:
  `resume` makes it before `App`, which reads its ARN when it deploys and fails without it, and `park`
  destroys it after. A change to its one rate rule is deployed by hand. See `docs/decisions/0098-*`.

- **Production is the same stacks, and one workflow deploys both.** `-c env=prod` synthesises what dev
  has, in the production account, less `Dns`: the domain's zone was made by hand and is looked up, never
  made. What differs is four members of `Site`: `www` only redirects to the apex, the SSR server is
  given `SITE_INDEXABLE=true`, the database keeps fourteen days of backups where dev's keeps seven
  (ADR 0107), and the site is behind basic auth until a pull request opens it, which is the launch.
  The redirect and the door are one viewer-request function, since a behaviour holds one for
  each event, and it is on a behaviour only where it has a job, so dev's distribution names none.
  `Deploy dev` and `Deploy prod` both call `deploy.yml`: a change to the steps is a change to both,
  and production's run waits for the `prod` environment's reviewers. **Each caller says
  `secrets: inherit`**, because a called workflow's job gets its environment's secret only when the
  caller passes it, and one that was not passed is empty there, with no error. A secret is named
  outright in `deploy.yml`, never as `secrets[…]`, which hands the runner every secret the job can
  read. Production's application stack is first made by hand, with `dev-env.mjs resume --env prod`,
  once the holding page's stack is destroyed, since the two answer by the same names. `scripts/site.mjs`
  restates `Site.cs` for the two scripts, and CI holds it to each synthesis with
  `scripts/check-site.mjs`. Nothing of it is deployed yet. See `docs/decisions/0103-*` and
  `infra/README.md`.

- **The SSR server holds an idle connection 5 seconds longer than the balancer, which the stack tells it,
  and it does not start without being told.** The server has to be the side that holds on longer. When Node
  closes first, the balancer can send a request down a connection that is closing, and the viewer gets a 502
  that no log of ours records. Node's default is five seconds, and `react-router-serve` had no way to change
  it. So the server is our own, `server/index.ts`, which Node runs as TypeScript, in the image, `npm start`
  and both harnesses. `BalancerIdleTimeoutSeconds` in `AppStack.cs` is the one place the number is written:
  the stack gives it to the balancer and to the SSR task as `BALANCER_IDLE_TIMEOUT_SECONDS`. **Never give
  that variable a default**, in the server or the Dockerfile. CI never sees the task definition, so a
  default would let a misspelt name deploy a server on a guess; without one, that deploy fails and rolls
  back. Raising the timeout is a deploy whose old task keeps its old keep-alive until it is replaced; lowering
  it is always safe. `createApp` is `react-router-serve`'s app, piece by piece, so a React Router major means
  re-reading that package's `cli.ts`. See `docs/decisions/0093-*`.

- **CI gates every pull request, whatever branch it targets, and an advisory can turn it red
  overnight.** Beside the builds and tests it checks the formatting, audits every package (NuGet's at
  every severity, npm's at high and critical), scans every commit for secrets, and builds both images,
  starting the SSR one. A finding with a fixed version is fixed; one with none (in Lighthouse CI's
  tree, none in range) is suppressed by its advisory, in `Directory.Build.props` or
  `myvideogamelist.client/scripts/audit.mjs`, never by lowering the level. A credential committed on
  purpose, or a test fixture that looks like one, is allowed by its value and its file in
  `.gitleaks.toml`. Once the owner's ruleset is on, the job names are its required checks: a job it
  does not name gates nothing, and a name it requires that no job reports any more holds every pull
  request, the renaming one included, so change the ruleset just before merging a rename. See
  `docs/decisions/0061-*`.

- **The PostgreSQL container volume mounts at `/var/lib/postgresql`, not `.../data`.**
  PostgreSQL 18 images changed this and refuse to start if they find data at the old path. The
  symptom is a container that restart-loops with an error about `pg_ctlcluster`.

- **Secrets never go in `appsettings.json`.** Local: `dotnet user-secrets set "Igdb:ClientId" "…"`.
  Deployed: `Igdb__ClientId` / `Igdb__ClientSecret` environment variables. User secrets load
  only in the Development environment — running as Production locally will fail IGDB calls.

- **Email leaves through `IEmailTransport` alone, and a deployment with no sender does not start.**
  SES wherever `Email:Ses:Region` is set; in Development, `.eml` files in `mvgl-outbox` under the
  system's temp folder, whose path the log names; anywhere else, a startup failure unless
  `Email:OutboxPath` names a folder. That is why the migration bundle, the migration task and both
  test hosts set one. Dev sends as `mvgl-dev-email`, a role in the production account, which has
  SES production access. SES's own sending authorization would not do: a delegate's account has to
  leave the sandbox itself. So every email dev sends counts against production's reputation. **No
  log line or exception holds an address**: SES's refusal names the recipient, so
  `EmailNotSentException` carries its text masked and no inner exception. The sender's address is
  `EmailIdentity`, which the CDK app compiles too: the role allows that address and no other. See
  `docs/decisions/0088-*`.

- **A bounce or a complaint stops all mail to that address, in SES, and the API is never told.** Every
  send names the configuration set `mvgl-email` (`EmailIdentity.ConfigurationSet`), which
  `Mvgl-prod-Email` makes. The set sends nothing to an address on the production account's suppression
  list, and publishes each bounce and complaint to the owner through `mvgl-prod-alerts`. SES accepts a send
  to a suppressed address and drops it, with a message id, so no flow can tell that its email will never
  arrive, and every place that says an email was sent ends with the support address (`StillNothing`). Only
  the owner can lift an address (`infra/README.md`). Never keep a list of the application's own, and never
  send without the set: the role would allow it, but the set is what the events come from.
  An App deploy of a revision that names the set has to wait until `Mvgl-prod-Email` makes it. The same
  stack alarms on the account's bounce and complaint rates at half the level at which AWS reviews it. See
  `docs/decisions/0091-*` and `0111-*`.

- **An account signs in only once its address is confirmed, and "confirm first" needs the password.**
  Identity refuses an unconfirmed account before it checks the password and counts nothing, so
  `AuthController` checks it, counts a wrong one towards the lockout, and answers the 403 that offers
  the link again only to the password's owner; anything else is the usual 401. A link's token goes
  after the `#` (`EmailLinks`), never in a query string, which reaches request logs, cache keys and the `Referer`, and
  the page posts it: confirming signs nobody in, because the token outlives its use. Every account
  before the migration that turned this on was confirmed by it. A test that signs up goes through the
  link: `Browsers.RegisterAsync`, `e2e/outbox.ts`. See `docs/decisions/0089-*`. **A password reset
  is the same shape and signs nobody in either**: its link (`/reset-password#…`) works once, for an
  hour, from a token provider of its own whose lifespan the email reads (`PasswordResetTokens`); it
  confirms the address, ends the lockout, and ends every session at its next request through
  `SessionsEndedAt`, which `AccountSessions` reads beside the stamp, and takes off every provider the account
  signs in with (ADR 0113). Its writer, `AccountSessions.EndAll`,
  ends nothing without a write that also changes the stamp. The request answers 202 whatever it names.
  Every paced email goes through `EmailPace.SendAsync`, with a pace per kind and per account, so never
  two resets in five minutes. See `docs/decisions/0090-*`.

- **The key ring is shared through Parameter Store, and a deployment that names no store does not
  start.** The Data Protection keys sign the Identity cookie and seal the review cursor, and a ring
  nobody persists is remade by every process — so a deploy signs everyone out, with a clean log.
  `AddDataProtectionKeys` therefore persists to the path in `DataProtection:ParameterPath`, falls
  back to the user-profile ring in Development only, and otherwise **fails at startup** unless
  `DataProtection:AllowEphemeralKeys` says the loss is meant, which it is only for running the
  production image on a developer machine or the integration suite's test host (ADR 0057). Two things the code cannot check: the task role needs
  `ssm:GetParametersByPath` and `ssm:PutParameter` on that path — not `ssm:DeleteParameter`,
  because nothing deletes keys — and a missing read fails the first sign-in, not the deploy: the
  framework's `DataProtectionHostedService` reads the ring at boot, but a failure there is only
  logged, at Error, and the first protect reads again. Keep `SetApplicationName("MyVideoGameList")` — the default discriminator is the content
  root path, and changing the image's working directory would orphan every cookie while the keys
  stayed readable. One path per environment, so dev and prod cannot read each other's cookies. The
  proof is a session surviving a redeploy, which no local test can give. See
  `docs/decisions/0043-*`.
- **Nobody is an admin until named, in Development too.** `/admin` and its endpoints sit behind one
  policy that reads account ids from `Admin:AccountIds`, so name your own:
  `dotnet user-secrets set "Admin:AccountIds:0" "<account id>"`. Deployed, it is the id in the
  `/mvgl/<env>/admin-account-id` parameter, set by hand and read by the API's task as it starts, so naming
  an admin is that value and a restart of the service; the App stack does not deploy where the parameter
  is missing, and `none` in it names nobody (ADR 0102). An id, never a username — a name
  can be given up and claimed by somebody else. A later admin page goes behind the same policy, on
  the controller's class, and edits reference data only, never a user's — with one exception, the
  moderation card: on a reader's report it hides a review (`Reviews.HiddenAt`, a third gate every
  public read of a review must draw) or clears a display name, picture or bio, and never writes a
  member's words. A report is the reporter's row in `ContentReports`, deleted once an admin answers
  it. See `docs/decisions/0042-*` and `0076-*`.
  Its statistics count and never list: totals across every account, nothing that selects one. The
  `LastSeenAt` they read is written by `GET /api/auth/me`, once a UTC day, the one write behind a
  `GET`, so keep that endpoint uncached. See `docs/decisions/0051-*`.

- **IGDB is the source of truth for game data, but a library renders from `CachedGames`.** There
  are no local game/genre/platform tables; they were removed, and `UserGameEntry.GameId` holds an
  IGDB id with no foreign key. What exists instead is one `jsonb` row per IGDB id holding the mapped
  `GameDto`, rewritten in the background an hour before it is a day old (ADR 0052), and on read once
  it is, as the fallback; both go through `GameCacheService.Apply`, and both thresholds derive from
  `RefreshAfter`. **Anything rendering games somebody already tracks —
  lists, wishlist, favourites, public profiles — goes through `IGameCacheService`, never
  `IIgdbService`**, because that is what makes those pages survive an IGDB outage; browse, search
  and the game page's detail query stay live, since no local copy can answer a query over the whole
  catalogue. A row with a null payload is a tombstone meaning "IGDB has no such game", so a
  withdrawn game on somebody's list is not asked about on every page load. The table is not
  user-owned: no cascade, no export manifest entry. See `docs/decisions/0035-*`.

- **IGDB's `external_games.category` no longer exists.** Use `external_game_source` (Steam is
  `1`). Filtering on the removed field returns zero rows *silently* rather than erroring, so the
  symptom is an empty feature with a clean log. Suspect this whenever an IGDB filter returns
  nothing — check the field still exists before debugging your own code.
  `age_ratings.category` and `age_ratings.rating` went the same way — use `organization` (ESRB is
  `1`) and `rating_category`. *Requesting* a removed field is just as quiet: it is left out of the
  response, which hid every ESRB badge. `websites.category` went the same way: its absence made
  every game's "Official Site" whichever link IGDB listed first — use `type`, a `website_types` id
  (official is `1`). And a `where` over the rows of a game's `age_ratings` is matched against
  **one row**: `organization = 2 & rating_category = (4)` finds nothing for a game whose PEGI row
  and E10+ row are two rows, and `!=` means "some row differs", so no clause can ask for a row to
  be absent. That is why the ESRB filter drops games in `GetGamesAsync`; see
  `docs/decisions/0067-*`.

- **IGDB's Twitch figure does not count the largest games, so Just out never ranks by it alone.**
  `popularity_primitives` type 34 was next to nothing for Grand Theft Auto VI three days after its release,
  and zero for GTA V, League of Legends and Fortnite (read 2026-11-22), with no error and nothing to say
  why. The panel takes the games people followed ahead of their release (`hypes`, Coming soon's count and
  its floor) and the most watched, turn about, and a Coming soon pin holds on Just out once its game is
  out. The two lists are fetched, kept and lost apart, and the panel is whichever is left: one that comes
  back empty is logged once a day, judged without the pinned games, which come back by their id whatever
  became of the follows; one that cannot be asked for is logged and makes the panel partial, which
  `/api/home` reports as degraded. See `docs/decisions/0104-*`.

- **An IGDB release date is not always a day.** `release_dates.date_format` says how much of it is
  known — 0 the day, 1 the month, 2 the year, 3 to 6 a quarter, 7 nothing — and for anything but a
  day the stored `date` is a stand-in: the month's first day, the quarter's or the year's last. Read
  the period from `y`, `m` and `date_format`, and never select imprecise rows by `date` alone: a
  year-only 2027 is stored as 31 December and falls outside every window that ends before then.
  `IgdbService.BuildConnectedReleasesQuery` is the worked example; see
  `specs/release-timeline-and-calendar.md` §4 and §8.1.

- **Steam news and the home page's IGDB answers hold no database state**, deliberately, so the pending
  PostgreSQL move stays as cheap as it is today. See `docs/decisions/0012-*`. Keep derived,
  regenerable, TTL'd data in `IMemoryCache`; do not add a table for it.

- **The wishlist is not a sixth status, and it writes no events.** Its own table, service,
  controller, context and provider (`docs/decisions/0022-*`). The five statuses are exclusive by
  construction; wanting a game is not exclusive with playing it, so a game sits on the wishlist
  *and* in a list. `AddedAt` is its entire history — do not reach for `UserGameEvents`, and do not
  add a foreign key to `UserGameEntries`, because a wishlisted game usually has no entry at all.

- **Favourites are a second axis on the wishlist's code, so fix either one in the shared place.**
  `UserFavourites` has the wishlist's shape plus a hand-ordered position, and both write through
  `GameAxisStore` on the server and run on `useGameAxis` on the client — a race guard or a session
  stamp added to one provider by hand is exactly the drift ADR 0022 records. Each provider keeps its
  own context and pending set. A favourite is marked with a rosette, never a star, and is published on
  a public profile where the wishlist shows only its size. The showcase's hand order is on that shared
  code too — `moveInOrder` in `useGameAxis`, which the wishlist gives no `order` and so cannot use —
  and its steps are `moveInHandOrder` (`@/lib/handOrderMove`), which the backlog's move runs as well,
  so a step added there is added to both orders. A move's failure is `orderError`, never
  `mutationError`, which every game page's favourite toggle shows. The public profile shows the
  favourites in their order: the order crosses, the positions never do. The reader's own rosette is
  drawn on every card of their games and the site's, and on nothing of somebody else's profile,
  which is why `GameRefRail` takes `isFavourite` rather than reading the context. See
  `docs/decisions/0029-*` and `0064-*`.

- **`UserName` is the public handle, not the email — and login had to be fixed for it.**
  `SignInManager.PasswordSignInAsync(string, …)` resolves its first argument as a *username*, which
  worked only while registration set both columns to the address. `AuthController` now looks the
  account up by email and then by name and signs in the resolved user; reverting that reports itself
  to every user as "your password is wrong". The shape rules live in `UserNamePolicy`, and
  `Program.cs` configures Identity's own validator from the same constant — never state the alphabet
  twice. Uniqueness is Identity's index over `NormalizedUserName`, and **never check availability
  before writing**: Identity's own validator already reads before it writes and reports the ordinary
  case as `DuplicateUserName`, but the EF store does not translate the index violation two
  simultaneous claimants produce — it surfaces as a `DbUpdateException`. `UserNameClaimService`
  wraps both writes and turns that into the same `DuplicateUserName`, so go through it; never call
  `CreateAsync` or `SetUserNameAsync` for a username directly. After a real rename, refresh the
  sign-in: `SetUserNameAsync` rotates the security stamp, and the validator signs the user out within
  thirty minutes otherwise. **A name is never an address**: a profile is `/u/{publicId}/{userName}`,
  only the id is looked up (`PublicIdPolicy`), any other name is a 301 to the current one, and the id
  is never Identity's account id. Build an address with `profilePath`, and never look a profile up by
  name. See `docs/decisions/0027-*` and `0096-*`.

- **A profile is private by default, and the public document is hand-assembled.**
  `ProfileVisibility` defaults to `private` for new accounts as well as backfilled ones, on ADR
  0025's argument that a default is not consent. Two gates compose and the narrower wins: a public
  review on a private profile is visible to nobody. `PublicProfileService` reuses `StatsService`
  rather than re-deriving anything, but copies fields into `PublicProfileDto` **one at a time** —
  returning `UserStatsDto` would publish every figure ever added to the private profile, by nobody's
  decision. The one figure it counts itself is `recorded`: **a public figure counts only what the
  page shows**, so an entry holding nothing but notes, an ownership, tags or a private review moves
  no public number and lists nobody in the sitemap. Which entries count is `PublicProfileContent`'s
  alone (#346). A private profile, an id nobody holds and a segment that cannot be an id are the same
  404, before any redirect, so the endpoint cannot be used to ask whether an id has an account.

- **A public custom list may have no owner, and nothing may say whose it is.** A curated list
  (`CustomList.IsCurated`, "Curated by MyVideoGameList") sits under the admin's account and names only the site,
  so `PublicProfileContent.PublishedLists`, the one predicate every public read of a list draws, does not ask
  for its owner's profile. A read that answers with lists gives a curated one a null owner; a read *about* an
  owner (a profile, its counts, a report) draws `ProfileLists` instead. An account with a private profile can
  therefore have a page at the edge: never skip a withdrawal because the profile is private without asking
  about its curated lists. **Only a current admin may write one**, so a new write to a list asks
  `NotTheirsToWrite` in `CustomListService`; making it private and deleting it stay its owner's. See
  `docs/decisions/0117-*` and `0118-*`.

- **A page loads images only from the hosts its policy names, and an avatar's host is in two
  lists.** The document policy's `img-src` is `IMAGE_SOURCES` in `@/lib/securityHeaders`: this
  origin, IGDB's CDN and the avatar hosts. **An image from any other host does not load**, in
  development too, so a feature that shows one from somewhere new adds the host there on purpose.
  An avatar host goes in both `AvatarUrlPolicy.Hosts`, which says what may be saved, and
  `AVATAR_HOSTS` in `@/lib/avatar`, which `IMAGE_SOURCES` is built from; `serverMirrors.test.ts`
  reads the server's file and fails when they differ. A host joins only once seen to serve an avatar
  over HTTPS with `Access-Control-Allow-Origin`, no cookie and no reporting headers — Discord's CDN
  and Twitch's are off for those — because the picture is loaded anonymously, with no referrer, by
  every reader's browser. The address is stored as given and never fetched by the server. A display
  name sits beside the handle and never replaces it, and a bio is plain text because it is rendered
  as a text node. See `docs/decisions/0056-*`.

- **A statistic about the user must not depend on IGDB being up.** `/api/user/stats` reads only
  our own tables, derives everything at read time, and is deliberately uncached — every figure
  changes the moment a game moves. The platform and genre breakdowns are the one part that needs
  game metadata, so they are counted on the client from the lists already loaded; an outage costs
  those two rows and nothing else. Hours now exist — on playthroughs — so "most played on" is
  answerable and says "played"; the older "most of your games are on" row is a different claim about
  library composition and keeps its wording. See `docs/decisions/0023-*` and `0025-*`.

- **A new user-owned table has to be registered in the export manifest and cascade from
  `AspNetUsers`.** `UserOwnedDataTests` walks the EF model and fails otherwise — in both
  directions, so a stale registration for a table you removed fails too. It also checks the other
  edge: a **required** foreign key to a user-owned *parent* must cascade as well, because a child
  that cannot exist without its parent must not be left orphaned or block the parent's deletion.
  That is what makes the import sweep's bare `DELETE FROM "ImportJobs"` safe. An optional pointer
  between siblings is outside the rule — a review's link to the playthrough it describes is
  `SetNull`, so deleting one run does not take the prose with it. The three deletion rules — with
  the account, with a parent, and the review's unlink — are also run against PostgreSQL by the
  integration suite's `OwnershipCascadeTests`, which fails until its `RecordEverythingAsync` gives
  an account a row in the new table (`docs/decisions/0057-*`). The manifest is
  `UserDataExporter.Manifest`, keyed by entity `Type`, and it is the *only* place to register:
  `ExportAsync` walks it. The table must also be named in `LibraryResetService.Cleared` or `Kept`, whether
  Start over empties it, and `LibraryResetTests` fails until it is (`docs/decisions/0095-*`). A new *column* on a registered table trips nothing, because each section is
  a hand-written projection — add it to that reader too, as `Ownership` and `Notes` were
  (`docs/decisions/0030-*`). Statuses export as their `Key`, never the seeded id. The export is free
  and stays free — portability is a right, and the paid "Export" in the monetisation table is a
  nicer *format* on top, so do not put an entitlement check on `/api/user/export`. It makes no IGDB
  call, for the same reason the stats do not. **It reads one snapshot**: every section runs in one
  `REPEATABLE READ` transaction, so a new section must read through the context it is handed — a
  service or scope with its own context reads outside the snapshot. InMemory has no isolation and
  cannot see it; the integration suite's `ExportSnapshotTests` shows it holding against PostgreSQL,
  over the import's two sections only. **And the import reads it back**: `MyVideoGameListImportSource`
  reads the exporter's own records under every import rule, so a renamed property is renamed for both,
  but a file saved before the rename loses that field silently. `ExportRoundTripTests` asserts what
  comes back and what is meant to stay behind. See `docs/decisions/0024-*`, `0057-*` and `0083-*`.

- **A child table of the entry carries its own `UserId`, because the ownership guard keys on it.**
  `UserOwnedDataTests` selects user-owned entities by the *presence of a `UserId` property* and then
  demands a cascading foreign key tied to that column. A playthrough or a review keyed only through
  `UserGameEntries` would carry no such column, so it would escape both the cascade check and the
  export manifest without failing anything — a silent hole in somebody's data. So both carry
  `UserId` and reach their entry by a composite foreign key on `(UserGameEntryId, UserId)`, which is
  what makes "the child's owner is the entry's owner" a database constraint rather than a promise a
  service has to keep. See `docs/decisions/0025-*`.

- **No MVGL average is shown without its count, and under its floor the API does not send it.** The
  community completion times are medians, never means — self-reported playtime has a long idle-hours
  tail — and every bucket travels with `samples`. Both community endpoints count every member, private
  profiles included, so a figure over a handful of members is their own: the floors are the server's,
  `CommunityFloors`. Under five scores `/community-scores` sends the count and no mean, under twenty no
  distribution, and a tier of `/community-times` under three runs no median. `@/lib/score` restates
  them (`MIN_MEMBER_SCORES`, `MIN_DISTRIBUTION_SCORES`, `MIN_PLAYTHROUGH_SAMPLES`) for the sentences that
  say why a figure is missing, `serverMirrors.test.ts` holds them equal, and the client still checks
  the counts, so an API from before mid-deploy is held to them. IGDB's critic score keeps its floor in
  the client, `MIN_CRITIC_REVIEWS`. Only playthroughs with *both* a type and a duration are counted: the
  others would inflate a sample size behind a figure they did not help produce. See
  `docs/decisions/0016-*`, `0025-*` and `0094-*`.

- **A game's member reviews are fetched after hydration, never in the route loader.** The game page
  is edge-cached for an hour and servable stale for a day, so review text rendered into it would
  outlive its author withdrawing it by up to a day — and D14 invalidates profiles, not every game page
  an author has reviewed. `/api/games/{id}/reviews` and `/community-scores` therefore send `no-store`
  and keep no server cache either. The two cross different gates: the scores count every member, since
  an aggregate names nobody; the reviews list only those public on a public profile. The reviews page
  by an encrypted cursor over `CreatedAt` then the review id, **never by offset** — rows move while
  somebody reads, and an offset then skips a review for good — and never on a key that can change,
  such as the author's name. `GameEntryProvider` calls the hook's `reload` after the reader's own
  score or review changes, or the section beside it shows the write as though it had failed. See
  `docs/decisions/0028-*`. **The scores are the exception, because they name nobody**: the loader
  reads `/community-scores` and `/community-times` beside the game, so the member score is in the
  HTML a crawler indexes, and the hook's answer replaces the loader's figure after hydration. Each
  read has a one-second deadline, a render missing either is `no-store`, and under the floors the
  loader keeps only the counts, since its copy sits in the shared HTML for up to a day. Review text
  never enters the loader (ADR 0069).

- **The game page and the profile are each two tabs, and the reader's own record of a game is one provider.**
  `/games/:id` (Overview) and `/games/:id/yours` (Your game) are child routes of `GamePage`, which keeps the
  loader, the headers, the meta and the boundary; `/user` and `/user/settings` are `UserPage`'s. The list, the
  score, the wishlist and the favourite are `GameTrackingRow` in the hero, drawn the same size in the server
  render, signed out and signed in, so keep any change to it the same height in all three. Both it and the Your
  game tab read `useGameEntry()`, from `GameEntryProvider`, keyed on the account and the game; the Overview
  tab sits outside it on purpose, so a signed-in reader's arrival remounts only the hero. Your game is
  `noindex` and `no-store`. A game's related games are `GameDetailsDto.Related` and its completion times
  `TimeToBeat`, each one more IGDB query cached apart, and a null in either makes the render `no-store`, so a
  game IGDB has no times for is `TimeToBeatDto.None`, never a null (#352). See `docs/decisions/0084-*`.

- **A change of list clears the entry's hand-arranged position, and every writer of a status owes
  that.** `UserGameEntries.Position` is the backlog's "My order": a sparse number, null for a game never
  placed, and a place in the list the game is in *now* — so `ListService`'s moves and removals and the
  import's commit set it to null whenever `StatusId` changes, and the client's optimistic move does the
  same. A new path that writes a status and forgets puts a returning game at a stale number rather than
  among the unplaced, who queue by when they joined the list. The numbers are computed on the client
  (`planMove` in `@/lib/handOrder`) and stored as sent, checked for range by the DTO and by
  `CK_UserGameEntries_Position_Range`, and for the list; the control — drag, tap, or keyboard — is
  `useReorder`, which the favourites showcase reuses unchanged. `UserFavourites.Position` is the same
  number on the other axis, written through the same `HandOrderStore`; a favourite has no list to
  leave, so only its own removal loses its place. A new hand-ordered table needs its range check, and
  `HandOrderTests` fails until it has one and is named in that test's inventory; `ModelSnapshotTests`
  fails until a migration carries it. See `docs/decisions/0054-*` and `0064-*`.

- **A published custom list has an address of its own, so its owner's events have to name it.** A member's
  own lists are `CustomLists` and `CustomListItems`, not statuses: they write no event and need no entry, and
  render through the game cache. A list is shown to anybody but its owner only when it is public, its owner's
  profile is public and no admin has hidden it, which is `PublicProfileContent.PublishedLists`, the profile's
  gate included (unlike `PublishedReviews`); draw it in every public read's query. It is addressed by a
  `PublicId`, never its row's id, at `/list/{listId}/{name}` (`api/published-lists/{listId}`), where only the
  id is looked up and `customListPath` builds every address. **`/list/…` is not `/lists…`**: the edge passes
  `/lists*`, the owner's pages, through uncached and keeps a published list like any other page, so leave that
  pattern as it is. The page is `CACHE_PROFILE` and anonymous, and no profile path reaches it: a list's own
  withdrawal sends `/list/{listId}*` beside the owner's profile, whose lists section shows it
  (`ProfileWithdrawals.ListWithdrawnAsync`), and every owner's event the page shows (made private, renamed,
  deleted, a display name or picture changed or cleared, never a bio) sends each published list's path beside the
  profile's, read through `PublishedListsAsync`, before the delete for a deletion. A new
  such event owes the same. The limits and the cap, three and none for an admin, are `CustomListPolicy`'s,
  mirrored in `@/types/customList`. The owner's API is `api/custom-lists`; `api/lists` is the statuses. See
  `specs/custom-lists.md` and `docs/decisions/0117-*`.

- **A list's label reads `nameFor` from the lists context, never `LIST_NAMES`** — except on a public
  profile, which keeps the defaults because a rename is its owner's alone. `LIST_NAMES` is the
  defaults. A rename writes `UserListSettings` and nothing else, the five effective names must differ
  without case, and the names form edits only when `namesStatus` is `ready`: a failed read looks like
  "nothing renamed", and saving from it would reset every list. The lists page keeps its open list in
  its address by the list's id, `/lists?list=finished` (`@/lib/listsAddress`), never by that name, so
  a rename breaks no saved link. See `docs/decisions/0031-*`.

- **A tag is on the list row by id, and its name is `/api/tags`'s.** Every reader resolves
  `ListEntryDto.TagIds` through `useTags`, so a rename changes nothing on the lists and an id it does not
  know is not drawn. A game's tags are written as the whole set through `ListsProvider.setTags`, under the
  game's lock — they are on the row a move's rollback restores. Tags are the owner's alone: only the
  owner's reads may answer with a `ListEntryDto`, and `TagPrivacyTests` walks every anonymous action to keep
  it so. A tag change writes no event. See `docs/decisions/0065-*`.

- **Every write carries `X-MVGL-Request`, and `apiFetch` is what puts it there.** Cookie
  authentication means a browser attaches the session to a cross-site request as readily as to one
  of ours, so the API refuses any `POST`, `PUT`, `PATCH` or `DELETE` without that header — in local
  development exactly as when deployed. On the client, use `apiFetch` from `@/lib/api` for every
  write; a bare `fetch` is a 403 that looks like a bug. Calling a write endpoint from curl or
  Scalar means adding the header by hand. **Never add a permissive CORS policy**: an
  `Access-Control-Allow-Headers` that admits this header from an arbitrary origin undoes the whole
  guard. See `docs/decisions/0033-*`.

- **Two processes serve two sets of security headers, and the document set lives in
  `entry.server.tsx`.** The API's policy is `default-src 'none'` because JSON loads nothing; a page
  under that policy would be blank, so the document set is separate and is applied in
  `entry.server.tsx` — the only place every document response passes through, since a thrown
  `Response` bypasses a route's `headers` export unless that route is its own boundary. That file is
  otherwise `react-router reveal`'s output and must be re-diffed against it on a React Router major.
  On the API side the headers attach with `OnStarting` rather than on the way in, because
  `UseExceptionHandler` clears the response — headers included — before writing a 500 or a 502.

- **A document runs only the scripts its own render wrote.** Its `script-src` names a nonce drawn
  once per render in `entry.server.tsx` and handed to `<ServerRouter>` and to the stream; an inline
  script without it never runs, and a page whose hydration scripts never run is dead. A new inline
  script of ours goes in by its hash in `documentPolicy`, as the look script does, and
  a script from another host is refused until a record decides its hosts or `'strict-dynamic'`:
  Cloudflare's, for Turnstile on the sign-up form, is the one so far (ADR 0092), and Google's tag (#242)
  will be the next. A shared cache keeps the nonce whole only because header and
  body are stored together, so **nothing at the edge may set, rewrite or remove
  `Content-Security-Policy` on a document** — a response headers policy replacing it names no nonce
  and every page dies — **and no document may carry an `ETag` or `Last-Modified`**, because a 304
  keeps the old body under the new header. A HEAD carries no policy, and a document a shared cache
  may store is sent whole rather than streamed, so that its nonce is never seen before its body is
  final. On a shared page that nonce is public, so **never add a sink that parses a string as markup
  in the browser** (`dangerouslySetInnerHTML` of anything but a constant, `innerHTML`, `srcdoc`, …):
  0053 §2 holds because there is none (#250). The root renders `<Links nonce="">` on purpose —
  without it every page reports a hydration mismatch in development. See `docs/decisions/0053-*`.

- **A third party's failure is a 502, our own throttle is a 503, ours is a 500, and a reader who
  left is a 499.** IGDB calls go through a resilience pipeline — retry outermost, then the breaker,
  then the four-a-second limiter, then a per-attempt timeout, with a total timeout over all of it.
  That order is load-bearing: with the limiter outside the retry it would pace *operations*, and
  three attempts would share one permit. Every error body is a `ProblemDetails` with a `traceId`,
  which means writing it through `IProblemDetailsService` and never by hand; the exception itself is
  included in Development only. That `traceId` is the request's W3C trace id, so it is the id the page
  that made the call names (see "One id names a request" below). `/readyz` still answers 200 while IGDB is down, deliberately. See
  `docs/decisions/0034-*`.

- **Sign-up asks Cloudflare's Turnstile first, and only sign-up does.** It is the one form that mails an
  address a stranger typed, from the SES account production's reputation lives in, so `Register` asks
  Cloudflare about the form's token before it looks at anything else: refused is a 400 that makes no
  account and sends nothing, Cloudflare unreachable is a 502, and asking spends the token, so the form
  draws the widget again after any failed attempt and the server never retries. That 502 carries a
  sentence of its own: `UpstreamFailureHandler`'s detail is about IGDB, so a call to any other service
  throws `UpstreamUnavailableException`. Each environment has its
  own widget, its pair in `mvgl/<env>/turnstile`, set by hand; the page asks `GET /api/auth/turnstile`
  for the site key when the form opens, **never with `credentials: 'omit'`**, which withholds the dev
  site's basic auth from a path its door does not let through. **A deployment with no keys starts and
  takes no sign-ups**, with a 503 and an error in the log, because the migration task boots the same host,
  and the placeholder the Data stack makes the secret with is no keys (`TurnstilePlaceholder`, which the
  CDK app compiles too); **a Cloudflare test secret
  outside Development does not start**, because it passes whoever asks. Development with no keys uses
  the always-passing test keys. Tests never reach Cloudflare: the integration suite's
  `JudgingTurnstile`, the client's `@/test/turnstile`, and the e2e stand-ins. See
  `docs/decisions/0092-*`.

- **Signing in with a provider links only what the provider proves, and its redirect address is
  configuration.** The callback is `/api/auth/signin-{provider}`, under `/api/` so the edge routes it, and
  the address the provider is given is `Email:SiteUrl`'s origin, put in by two overrides on the handler
  (`GoogleSignInHandler`): the framework's own is built from the request, which the dev server forwards
  over plain HTTP. What an answer may do is `ExternalSignInRules.Decide`, over two claims each provider's
  registration sets and nothing else: *vouched* (Google's `email_verified`; Discord's `verified`) and
  *authoritative* (an `@gmail.com` address or a Workspace `hd`, Google's own rule; never Discord). **Never link to, or confirm, an unconfirmed
  account by a provider**: whoever chose its password never proved the address, and the reset link is how
  its owner claims it. A vouched address that is not authoritative links only on the account's password,
  counted towards the lockout. A new account still chooses its name, through
  `UserNameClaimService.RegisterWithLoginAsync`, the account and its link in one transaction, confirmed, with
  no password, no email and no Turnstile. An account with no password is answered 409 `noPassword` at Delete
  account and Start over, and gets one only through the reset link, never a form: the session alone must
  not be able to. The keys are SecureString parameters under `/mvgl/<env>/sign-in`, which the API reads as it
  starts (`SignInParameters`): absent is a provider not offered, while a mistyped name or half a pair stops
  the host. A password reset takes every provider off, since the inbox is what owns an account. No log line
  holds an address or a provider's id. **An address that came from Discord is mailed only about its account,
  and only when its owner asks** (Discord's Developer Policy, rule 7): never add mail that goes out unprompted
  without an opt-in. Discord's handler is the framework's generic one at API v10, with Discord's User-Agent and
  its issuer checked. See `docs/decisions/0113-*` and `0114-*`.

- **The rate limiter is narrow on purpose, and the lockout says nothing.** Ten attempts per address
  per five minutes on login, register, the confirmation's resend, the password reset's request and a
  provider's sign-in's two steps, its name and its password, only, which share one budget (ADR 0089,
  0090, 0113); not on the reset itself, whose token cannot be guessed — the SSR server calls this API for every visitor, so
  a limit partitioned by address anywhere a loader reaches would throttle the whole site as one
  client. Identity locks an account after five failures but answers exactly as it answers a wrong
  password, because announcing a lockout tells an attacker the account exists. The password typed again
  to delete the account or to start over counts towards it too (`docs/decisions/0095-*`). Forwarded headers
  are off until configured, and turning them on without naming the proxy **fails at startup** rather
  than trusting whoever sends the header. Behind CloudFront, **`ForwardLimit` stays 1**: the
  middleware checks each hop against the trust list, and the CDN's address is never in the
  balancer's subnets, so raising it to 2 quietly leaves the limiter partitioned by edge server. The
  balancer preserves the header instead, which is safe only while nothing but CloudFront can reach
  it. See `docs/decisions/0044-*`. **The one other limit is per account, and never on a withdrawal**:
  making a profile public and changing a public name's letter case, ten and three a day, because each
  lets a withdrawal that goes to the edge at once be repeated; the rest of an account's withdrawals are
  paced by `WithdrawalHold` instead, a minute apart and twenty before one every fifteen minutes, so one
  account cannot spend the day's invalidations. A moderator's withdrawal goes at once. See
  `docs/decisions/0081-*`.

- **A list move asks about a playthrough and never writes one.** `PUT /api/lists/{gameId}` answers whether it
  moved and the game's unfinished run (`UnfinishedPlaythroughs`), and once it has saved, the toast asks to start
  a run (to Playing, nothing unfinished) or finish that one (to Finished); nothing else asks, because a run
  cannot say "abandoned" and a finish date counts as a finish (ADR 0047). Only a yes writes, through
  `/playthroughs/start` and `/{id}/finish`, which take the entry's row lock so a late or doubled yes makes no
  second unfinished run, as every write of a game's runs in `PlaythroughService` does: keep it there. The day is the reader's, named in the toast
  and sent as shown. Every move reaches the toast through `ListsProvider.addToList`'s `moves`, and its wording
  and timings are `@/lib/playthroughPrompt`'s alone. See `docs/decisions/0097-*`.

- **Never change a game's status without recording an event.** `UserGameEvents` is append-only
  and is the only record that a transition happened — `UserGameLists` holds current state and is
  overwritten on every move. A direct `UPDATE` to `StatusId` leaves a permanent hole in a history
  no migration can reconstruct. Go through `ListService`, and note that a move to the status a
  game already holds must record nothing. Events are deleted only by their owner, behind the password: with
  the account, and by Start over (`LibraryResetService`), which empties the library and keeps the account; a
  game's own deletion keeps its events. See `docs/decisions/0018-*` and `0095-*`.

- **The import is the one exemption from that rule, and `Origin` is what makes it checkable.**
  `ImportService` writes statuses without events, because a tracker export records a shelf rather
  than a transition and an event would carry the import's own timestamp as permanent fabricated
  history. So `UserGameEntry.Origin` names the source — `manual` means every status that entry has
  held has an event behind it, anything else means it may not — and it is set whenever the import
  writes a status, over an existing entry as well as a new one. The import never stamps `ScoredAt`,
  and never stamps `StatusChangedAt` from its own clock, for the same reason: an imported status takes
  the moment its source gives for the game reaching its shelf, or none (`docs/decisions/0087-*`), and a
  date added is the source's to the second where it knows the second. **An imported playthrough's type is the source's completion level, translated
  by the source**: Grouvee's "Main Story" and "Main Story + Extras" are `normally`, "100% Completion"
  is `completionist`, and nothing imported is `rushed`. A typed run with a duration feeds the
  community medians, so only strings seen in a real export are mapped and anything else stays
  untyped, and a level alone never makes a run — every game Grouvee shelves gets an empty row reading
  "Main Story" (`docs/decisions/0050-*`). Anything later that assumes "every status has an event" —
  an activity feed, an audit, a backfill — has to consult `Origin`. **The activity statistics are
  the reader that no longer assumes it**, and they do not consult `Origin` either: for a game whose
  status changes say nothing
  of that kind they count its playthroughs' dates — finishes from `FinishedOn` unless it has a move
  to Finished, its first start from its earliest date unless it has a move to a started status — so
  a status change always takes precedence, per game and per kind, and every playthrough is read
  whatever its entry's origin — which would not find every imported run anyway, since the import
  sets it only where it writes a status. Drops, the median time to finish and the transition count
  stay events-only, `LogStartedAt` stays the first status change, and no event is ever synthesised
  to make an import count. See `docs/decisions/0026-*`, `0037-*` and `0047-*`.

- **The owner's history is a union of rows, and a score's moment is `ScoredAt`.**
  `/api/user/history` is one `UNION ALL` of the events, the entries' `ScoredAt`, and the
  playthroughs' start and finish dates, paged by an encrypted cursor over (moment, kind, id) and
  never by offset. It adds no event type and writes nothing of the user's. **Only `SetScoreAsync`
  stamps `ScoredAt`**: when the user's score changes, never on a same-score write, cleared with the
  score, never backfilled, never by an import. **Any other path that changes a score must clear
  it**, or the history dates a score at a time nobody gave it — the check constraint refuses only a
  moment with no score — and every write that changes a score goes through
  `EntryStore.WriteScoredAtWithScore`, because EF updates only the columns it saw change and a tab
  that scored the game meanwhile would keep its moment. A playthrough's day sorts at noon UTC and
  goes out as the day; an imported status and an undated score have no item, and the page is told
  how many of each from `Origin` and the null `ScoredAt`s. It lists a run's finish beside a move to
  Finished, where the chart counts one (ADR 0047's precedence is a counting rule), and it is not on
  the public profile. See `docs/decisions/0062-*`.

- **A closed import has no rows, and a review is only ever of a pending job.** A commit or a cancel
  deletes the job's `ImportRow`s in the same `SaveChangesAsync` that closes it (ADR 0037, ADR 0039),
  because by then everything a row held has become a `UserGameEntry` or a count on the job and
  nothing re-serves it. Two things follow that are easy to undo by accident: `CommitAsync` reads its
  rows **tracked**, since attaching no-tracking copies in order to delete them throws whenever the
  same scope already holds those rows; and `GetReviewAsync` scopes to `State == pending`, or
  `/import/{closedJobId}` renders an empty but fully actionable review over an import that is
  already over. What retention then keeps is a receipt — the job row, its file name and its four
  counts. **The per-row failure report is not stored anywhere**: it is built inside the commit's own
  response, so §C5's promise is kept by that response and by nothing else. The client is told when
  a job dies through `ImportJobDto.ExpiresAt` and **never holds a copy of the retention windows** —
  two `TimeSpan`s restated in TypeScript would drift, and where it would show is a screen telling
  somebody their part-finished review is safe for longer than it is. A job already gone answers
  404, which the review screen renders as the end of that import rather than as a retryable error.

- **Scheduled work is a `BackgroundService`, and there are three.** `ImportRetentionService`
  sweeps expired import jobs hourly, and is the shape the others copy (ADR 0038);
  `GameCacheRefreshService` rewrites `CachedGames` rows from IGDB an hour before a reader would find
  them a day old, and `SteamNewsRefreshService` fetches the Steam feeds people are reading before
  they expire (ADR 0052). The CloudFront invalidator is a fourth hosted service, but works a queue
  rather than a clock (ADR 0058). Three things about them are easy to get wrong: a hosted service is a
  **singleton**, so it takes `IServiceScopeFactory` and makes a scope per tick rather than injecting
  the scoped `DbContext`; an exception escaping `ExecuteAsync` **stops the whole host**, so the loop
  catches per tick — `ScheduledWork.AddScheduledWork` registers every scheduled service and is the
  **only** place allowed to configure `HostOptions`, which is what lets a test assert that behaviour
  out of the application's own registration instead of out of a bare `new HostOptions()` that says
  nothing about us; and each runs **once per ECS task**, so the two on the database serialise on
  `pg_try_advisory_xact_lock` — the transaction-scoped variant, because a session lock survives on
  a pooled connection after it is returned. That transaction runs inside
  `db.Database.CreateExecutionStrategy()`, which never retries today and stops either job throwing
  `InvalidOperationException` on the day somebody adds `EnableRetryOnFailure` to `UseNpgsql`:
  **EF refuses a user-initiated transaction under a retrying strategy**, and the job would fail
  into the log on every tick for ever without anything else breaking. A tick that cannot take the
  lock **counts what is waiting** rather than just returning: the try-lock is false when *any*
  session holds the key, so for the sweep, work still expired after six skipped ticks running means
  the holder is not a sweep, and that logs a warning. The refresh cannot use that rule — rows fall
  due all day, so work is nearly always waiting — and warns instead, hourly, while any row is
  **twenty-five hours old**, which no row reaches while the refresh keeps up. A batch whose answer
  cannot be read, or whose write PostgreSQL refuses, is held back an hour rather than retried at the
  head of the queue for ever. It holds its lock
  **across the IGDB request**, so no two tasks pay for the same rows, bounded at fifteen seconds
  because the transaction also holds back any migration of the table; once IGDB has answered it
  **saves and commits on `CancellationToken.None`**: the stopping token bounds the work, not the
  write (#96); the integration suite's `GameCacheRefreshJobTests` runs the lock, that commit and a
  refused write against PostgreSQL. Unlike the sweep it writes tracked rows, so **each attempt clears the change
  tracker** — under a retrying strategy a commit that failed after its save would otherwise leave
  the retry rows already marked saved, and stamp the stale payload fresh. Its pace, one request of
  fifty ids a minute, is the `GameCacheRefresh` section, checked at startup. **The Steam refresh
  takes no lock, deliberately**: what it warms is its own process's memory, so a lock would leave
  every other task's feeds cold, and it refreshes only the feeds read since they were fetched, so
  what it adds is at most one request per feed after its last read. A stalled sweep or refresh is
  deliberately **not** a `/readyz` failure — the instance still serves.
  Retention is two windows, not §S9's one, and **which one applies is decided by
  `CompletedAt`, never by `State`** — `MaxPendingJobs` counts from the same column so the cap and
  the sweep mean the same jobs, and `CK_ImportJobs_Completion` keeps the two columns agreeing.
  Seven days from `CompletedAt` for a closed job, fourteen from `UpdatedAt` for an unfinished one, because a job
  nobody finished reviewing has no completion and would otherwise hold a `MaxPendingJobs` slot for
  ever. **`UpdatedAt` is the last saved decision, never the upload** — every write to a job stamps
  it, so the pending window is silence rather than a deadline, and a review worked through over
  several weekends is not deleted underneath its owner. **`ExecuteDeleteAsync` needs a relational provider**, so the predicate is an `Expression`
  the tests run against InMemory and the deletion itself is not unit-tested — the integration
  suite's `ImportRetentionSweepTests` runs it, batches and lock included, against PostgreSQL
  (`docs/decisions/0057-*`). It deletes **twenty-five jobs per statement and commits each
  batch**, because one unbounded `DELETE` over a backlog exceeds Npgsql's thirty-second default,
  rolls back, deletes nothing, and is retried identically every hour for ever. Each batch
  **commits on `CancellationToken.None`**: the stopping token bounds the work, never the write
  that keeps its result, or a shutdown landing between a batch's `DELETE` and its commit would
  roll back a batch already done, leaving the next sweep to repeat it (ADR 0038 §4). And because it
  deletes rows no request asked it to, **every `ImportService` write stamps the job and treats an
  `UPDATE` that matches no row as "swept"** — the 404 each endpoint already had, rather than the 500
  an unclaimed `DbUpdateConcurrencyException` becomes. Anything else that deletes out from under a
  request owes the same.

- **A new import preset is an `IImportSource`, not a parser.** The seam is file → canonical rows,
  one level up from the column map `specs/csv-list-import.md` proposed, because Grouvee's export is
  a nested document that no column map can describe. Everything after that seam — the review, the
  matching, the conflict check, the commit, the failure report — is shared and must stay
  source-agnostic. A row carrying the source's own IGDB id needs no matching at all, which is why
  **the upload still makes no network call**: matching is a separate endpoint, for the rows a
  source could not name, and keeping it there is what stops an IGDB outage turning "store my file"
  into "nothing matched" (ADR 0037).

- **The matcher would rather not answer, and most of what makes that true is not obvious.**
  `ImportMatching` decides which IGDB game a title names, and every rule in it exists because a
  wrong automatic match is pre-checked on the review screen and writes a game its owner never
  played into a library nobody audits, while a missed one costs a click (ADR 0040). Six things are
  easy to undo by accident. **There are two keys and only one of them may answer**: `Normalise`
  decides a match, `WithoutEdition` may only *offer* a candidate — move edition-stripping into the
  first and "Dark Souls" stops being an offer to somebody importing "Dark Souls Remastered" and
  becomes a silent answer. **IGDB holds a row per release, not per game**, so §M2's "exact title,
  single candidate" fires for almost nothing real — seven rows are titled exactly "Final Fantasy
  VII" — and what separates the canonical row from its re-release stubs is `RatingCount`, read as
  *how many people track this row* and never as a score. **Truncating a candidate list
  manufactures confidence rather than costing a match**: the dominance rule can only weigh what it
  is shown, so `CandidatePool` is a whole page of twenty and the decision is made over everything
  that cleared the floor, with §M3's cut to five applied afterwards. **The search term is the
  user's own spelling** (`Tidy`), not the normalised key — IGDB's search is not fuzzy, folds
  numerals itself, and ranks the real Ocarina of Time lower when the article is stripped, so
  rewriting the term is guessing at somebody else's tokeniser. **`unlooked` and `unmatched` are
  different states and both are needed** — nobody has asked, against somebody asked and IGDB had
  nothing — because collapsing them makes every pass re-ask the questions the last one failed; a row
  with no id is born `unlooked`, and a pass selects on it. And **an IGDB failure is a 502, never
  "nothing matched"** — one is a sentence somebody acts on by trying later, the other by giving up.
  The roman-numeral fold stops at thirty because the cap *is* the guard: `MIX` is a canonical 1009.

- **A matching pass answers with the rows it examined, never the review.** `POST
  /api/import/jobs/{id}/match` resolves a bounded batch and the client repeats it, so returning the
  whole job each time is quadratic where it hurts most: the five-thousand-row id-less export this
  exists for is ~250 passes, and rebuilding the review on each is about a gigabyte of JSON to import
  one file. The client merges what came back and **stops when a pass hands back no row it moved** —
  an exact fact rather than a count diffed between snapshots, and the thing standing between a bug
  and a browser tab hammering IGDB for ever. Every `ImportService` write goes through
  `SaveTouchingAsync`, which is where the retention stamp and the swept-mid-request 404 live
  together; a new write that stamps by hand gets one of the two wrong.

- **A score without its review count is not shippable.** IGDB's `aggregated_rating` is an
  unweighted mean with no minimum, so a game with one perfect review scores 100. Every score in
  `GameDto` travels with its count, the browse query requires
  `aggregated_rating_count >= 8`, and the client suppresses badges below
  `MIN_CRITIC_REVIEWS`. Search is deliberately *not* filtered this way. See
  `docs/decisions/0016-*`.

- **Each browse order carries its own floor, and a search carries none.** Top rated keeps 0016's eight
  critics; Popular needs ten ratings; Newest and A to Z need ten ratings *and* a critic, because
  without one they fill with shovelware. The filters apply to a search, but never an order: IGDB
  answers a `search` with a `sort` with a 406. Every browse parameter is in the URL through
  `@/lib/gameBrowse`, and all seven belong in the CDN cache key — the allowlist in
  `infra/src/Infra/Edge.cs`, which also decides what reaches the origin at all. See
  `docs/decisions/0032-*`.

- **Stars mean the user's own score and nothing else.** One `ScoreInput` — five stars, half-star
  steps, which is exactly the 1–10 the database stores. Everything averaged from other people
  (critic score, IGDB player rating) is a number out of 100 in a `ScoreBadge`. Do not add a second
  score control, and do not put stars on an aggregate: that mix-up is what
  `docs/decisions/0021-*` exists to prevent.

- **Every colour is a token from `src/theme.css`, and `npm run lint` refuses any other.** Style
  anything new with them:
  - as classes, such as `bg-surface`, `text-fg-muted`, `border-line` and `bg-primary-600`;
  - as `var(--color-surface)` in a stylesheet;
  - with an opacity on the token for a translucent colour: `bg-page/95`, or
    `color-mix(in srgb, var(--color-page) 95%, transparent)`.

  Never write a hex, an `rgb()`, a named colour or a Tailwind palette class such as `text-slate-400`,
  and not `var(--color-slate-400)` either. When no token fits, add one to `theme.css`, named for its
  job, not its look. The one exception is translucent black and white, for shadows and scrims.

  There is one theme, dark, and no `light:` variant (ADR 0048). A change meant to look the same is
  checked with `npm run visual`. See `docs/decisions/0049-*`.

- **The site is drawn in the reader's look, and every palette but the default is worked out.** A look is a
  palette, a background pattern and its tint, stored on the account by name (`LookPolicy`) and carried on
  the profile as `look`. A palette is two colours in `theme.css`, a page and an accent, and the surfaces,
  lines, text and primary are worked out from them in its `@supports` block, so **a new token of those kinds
  needs its line there too**, or every palette but the default keeps the default's value; a colour that
  carries meaning, or the brand's, stays out of it. `LOOK_SCRIPT` puts the browser's copy of the look on
  `<html>` before the first paint and is admitted by its hash, `LOOK_SCRIPT_HASH`: change the script, or a
  list it is built from, and the hash with it (`look.test.ts` says what it should be). A palette or pattern
  added is a name in `LookPolicy`, in `@/types/look` (`serverMirrors.test.ts` compares them) and in a
  migration's check constraint. The server checks only the shape; whether a custom palette reads is the
  settings page's check, measured off the page (`@/lib/lookChecks`): **only a background the body text
  cannot be read on is held back**, drawn and not saved, and the other checks are advice shown beside a
  palette that is saved. The logo's badge and wordmark read `logo-badge`, `logo-tick` and `logo-word`,
  which follow the accent; the `brand-*` tokens stay the brand's. The patterns are `PagePattern`, one element at each end whatever the drawing. **Only admins may
  choose a look for now** (`LookPolicy.CanChoose`, and the admin policy on `PUT /api/user/look`); the
  profile carries the look an account is *drawn* in, the default for everybody else, and the card shows
  them Coming soon. A paywall replaces that function and that policy and nothing else. The browser's copy
  outlives a sign-out and is forgotten only with the account. See `docs/decisions/0082-*`.

- **Text is set by its role, in one of three self-hosted families, and corners are tokens too.**
  `type-display` and `type-title` (Archivo), `type-kicker` and `type-meta` (DM Mono), and Schibsted
  Grotesk for everything else, as the default (`src/type.css`). The fonts are served from this origin
  out of the `@fontsource` packages, Latin and Latin Extended only, with the three that draw most of a page
  preloaded by `root.tsx`. Archivo is not the package's variable file but its two faces, 125%/800 and
  100%/700, cut by `npm run fonts` into `src/assets/fonts/` and committed: anything else asked of it is
  drawn in the nearer face, and another width or weight is another face there. A new face or family is
  kilobytes on every page, which a phone pays before its largest paint, so check the Lighthouse audit.
  Every radius is a token redefined small in `index.css`. A section of a page opens with a heavy rule, not
  a box. The rule, the two buttons and a link's underline are utilities in `index.css` (`rule-heavy`,
  `btn-primary`, `btn-outline`, `text-link`), and a stylesheet takes those and the type roles with
  `@apply` under `@reference "../index.css";`, never restated. See `docs/decisions/0075-*`.

- **Two game field lists, and putting a field in the wrong one fails quietly.**
  `GameListFieldList` feeds every query; `GameDetailFieldList` is concatenated onto it only by
  `GetGameByIdAsync`, which is why `GameDto.Details` is null everywhere else. A field a *listing*
  needs that lands in the detail list is null in every grid and populated on exactly one page.
  See `docs/decisions/0017-*`.

- **Every route must declare a `Cache-Control` via its `headers` export**, because CloudFront
  applies its own default TTL when the origin sends none. The root default is `private,
  no-store` so forgetting fails closed. Policies live together in `@/lib/cache`; see
  `docs/decisions/0013-*`.

- **The home page is kept twice at the edge, by `mvgl_signed_in` and no other cookie.** The API sets
  that flag while a browser is signed in, naming nobody, from the sign-in cookie's own events and
  `/api/auth/me` (`Security/SignedInFlag.cs`); `/` and its `/_.data` have a CloudFront behaviour whose
  key holds it, and the home loader draws the signed-in top section from it until auth answers. Never
  put another cookie, least of all the session's, in a cache key. A part of the signed-in band that the
  server render draws is a skeleton, never the reader's data, and never anything read from the reader's
  clock — the two-week line is drawn as its heading and a sentence. See `docs/decisions/0074-*`.

- **To keep something out of a search index, say `noindex` — never `Disallow` it.** A crawler
  refused by robots.txt never requests the page, so it never sees the `noindex`, and the bare URL
  can still be listed. So `robots.txt` disallows nothing, on purpose: a deployment is indexable only
  with `SITE_URL` set *and* `SITE_INDEXABLE=true` on the front-end server, and any other sends
  `X-Robots-Tag: noindex, nofollow` on every response; the per-user pages carry their own `noindex`;
  and the API sends `X-Robots-Tag: noindex` so that `/api/` can stay crawlable — a crawler rendering
  a game page has to be able to fetch the member reviews the page fetches. An indexable route
  returns `pageMeta(...)` from `@/lib/seo` with a `path` **built from loader data, never from the
  request** (`/games/0012` renders, and has to say it is `/games/12`), and carries `site` in its loader
  data because `meta` runs in the browser too. The sitemap reads `CachedGames` and public,
  non-empty profiles and makes no IGDB call; the empty-profile test is the server's alone,
  `PublicProfileContent.ListedProfiles`, which the sitemap runs and whose answer the profile carries
  as `listed`, for `ProfilePage`'s `meta` to mark the page `noindex` from. Never restate it over the
  figures on the client: two tests that must agree drift apart (#346). Resource routes
  bypass `entry.server.tsx`, so they go out through `resourceResponse`, and so does a loader's
  redirect, through `redirectResponse`, with a `Cache-Control` of its own. See
  `docs/decisions/0036-*`. Structured data is a `script:ld+json` descriptor returned from `meta`,
  which `<Meta>` escapes — never a script tag of our own — says only what the page shows, and rates
  a game by its members' score alone, at `MIN_MEMBER_SCORES`; see `docs/decisions/0069-*`.

- **A degraded or error response must never be cacheable.** Caching a failure outlives the
  failure. Note four traps: a thrown `Response`'s headers are replaced by the boundary route's
  (the root reads `errorHeaders` to honour them); a page that fails *while rendering* is re-rendered
  as its error boundary over the headers React Router computed for the page — a game page's hour
  at the edge included — so `entry.server.tsx` sets `private, no-store` on any 5xx itself; a loader
  that degrades to a 200 has to attach `no-store` itself via `data()`; and an *API* that degrades to
  a 200 has to say so in its payload, because neither the loader nor a CDN can tell that 200 from a
  healthy one. `/api/home` does, with
  `degraded`, and the loader reads it failing closed — only an explicit `false` is shared-cached;
  `/api/games/{id}` does with a null `Related` or `TimeToBeat`.
  **A route with its own `ErrorBoundary` is its own boundary**, as the game and profile pages are, so
  its `headers` must hand on the thrown `Response`'s policy and fall back to `no-store`, with the
  success policy stated by the loader through `data()`. A client-side navigation's `.data` request
  reaches the throwing route's `headers` whether or not it has a boundary, so a route that answers
  one policy unconditionally, or falls back to a shared one, caches its failures there. A page that
  throws while rendering, after its loader answered, gets none of this: its `headers` answered for
  a page that worked, and only the entry's 5xx rule above keeps its 500 off the edge (#337). See
  `docs/decisions/0070-*`.

- **`fetch` rejects when the API is unreachable** — it does not return `!response.ok`. A loader
  that only checks `response.ok` turns a dead upstream into an unhandled 500. Wrap it and throw
  a deliberate 502. The same trap catches an optimistic mutation: with no `catch`, the change
  stays on screen as though it saved, and the rejection escapes unhandled.

- **`useUserStats` takes the account id, and that parameter is the guard.** It is mounted on the
  home page, which outlives a sign-out, so it follows the whole of the shape ADR 0022 settled on for
  the list providers: the account lives in reducer state beside the data, the transition is applied
  during render, and every completion is stamped with the account it was started for and dropped on
  a mismatch. The `AbortController` is not the guard — the abort runs in the effect cleanup, after
  the commit. Passing a constant, a boolean, or dropping the parameter puts one account's data under
  another's name. Apply the same shape to any new account-scoped hook.

- **Loaders run on the server**, where a relative URL has no origin. A loader calls the API with
  `loaderFetch(context, path)` from `@/lib/trace.server`, which resolves the path as `apiUrl()` does
  and sends the render's trace.

- **One id names a request from the page to the API's log, and a log line never carries a query
  string, a header or a form.** The root's middleware draws a W3C trace for every request React Router
  routes and answers with it in `X-Trace-Id`; `loaderFetch` sends it as `traceparent`, and the API
  continues it, so its log lines carry it as `TraceId` and its `ProblemDetails` as `traceId`. The lint
  refuses an import of `apiUrl` outside `@/lib/api` and `loaderFetch`, because the API would log a call
  made any other way under a trace of its own. A loader whose call failed throws
  `upstreamFailure(context, message)`, which is what puts the id on the error page, and a call that
  never reached the API is logged by `loaderFetch`, the one failure the API has no line for. Outside Development the API logs one JSON object per line, every scope included,
  and one line per request with its status; never lower `Microsoft.AspNetCore` below `Warning`, whose
  own request lines print the query, and a search can be an email address. `TraceIds.UseW3COnly()` in
  `Program.cs` is what stops a later-version `traceparent` writing its own text into every line. See
  `docs/decisions/0059-*`.

- **Never touch `window`, `document` or `localStorage` during render or in a `useState`
  initializer** — it breaks SSR. Read browser-only state through `useSyncExternalStore` with a
  fixed server snapshot, as `@/lib/useHydrated` does.

- **Route types** (`./+types/*`) are generated by `react-router typegen` into
  `.react-router/`. Bare `tsc` fails; run `npm run typecheck`.

- **New projects need no gitignore work** — build-output patterns are project-agnostic
  (`[Bb]in/`, `[Oo]bj/`). They were hardcoded per project once and leaked 112 DLLs.

## Conventions

Path-scoped conventions live in `.claude/rules/`: `backend.md` for C# and `frontend.md`
for the client. They load automatically when you work on matching files.

## Open work

The plan is the repository's GitHub issues, not a file. `gh issue list --label feature` is the
product work, `--label platform` the deployment, operations and quality work, and
`--label question` a decision still open with no feature attached; a `needs: …` label names the
gate an issue waits behind, and the pinned **What's next** issue holds the order. Before starting
on something, `gh issue view <n>`: the issue says what is already decided, with links to the
records and specs, and what is still open. A follow-up noticed mid-task goes into an issue — a
new one, or a checklist line on the feature's — never into a plan file. `ROADMAP.md` is the map
from the old plan's identifiers (`D12`, `N3`, `P5`, …), which code comments and records still
cite, to where each item lives now. See `docs/decisions/0041-*`.

## Pull requests and the changelog

A deploy tells the Discord server what it released, in the pull requests' own words: each one it
carries that has the `changelog` label has its `## Changelog` section posted to `#announcements`
(`scripts/changelog.mjs`). The owner reviews those words rather than writing them, so **whoever opens a
pull request decides whether a player would notice it, and if one would, gives it the label and the
section**:

- **What counts:** something a player can now do, see or rely on, or something that went wrong for
  them and no longer does. Not infrastructure, dependencies, tests, documents, refactors, the admin's
  pages, or anything only the owner would see. When unsure, add both: a label is cheaper to remove in
  review than to remember.
- **The section:** a `## Changelog` heading, then a bullet or two of one sentence each, written for
  players in plain words: what changed for them, never how. No issue or pull request numbers, no
  names of files, classes or tables, no GitHub links (the community is on Discord), and no `@`
  mentions, which are posted as text anyway. It ends at the next heading or at a "Generated with …"
  signature line, and an HTML comment in it says nothing.
- **Keep it true.** When review changes what a pull request does, its section follows. The deploy reads the
  description as it is on the day, so the label and the section can still be edited after the merge,
  until the release. A label with no section posts nothing for that pull request and warns in the
  deploy's log.

See `docs/decisions/0115-*`.

## Decisions

`docs/decisions/` records architectural decisions and the reasoning behind them. Read the
relevant record before changing anything it covers, and add one when you make a call that
future work would otherwise have to reverse-engineer. The ADRs are why the code is the way it
is; the issues are what is still to do.
