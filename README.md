# MyVideoGameList

A personal video game tracking app — think [MyAnimeList](https://myanimelist.net/), [IMDb](https://www.imdb.com/), or [Trakt.tv](https://trakt.tv/), but for video games.

Keep track of every game you've played, build your wishlist, manage your backlog, and see when the games you're waiting for come out.

---

## Features

- **Game Lists** — Organise your games into lists: *Playing*, *Completed*, *On Hold*, *Dropped*, and *Plan to Play (Backlog)*
- **Wishlist** — Save games you want to buy or try
- **Coming Up** — The next two weeks for your games on your home page: a new platform, DLC, a remaster or the next in the series, each saying why it is there, beside the big showcases and store sales
- **Showcases and Sales** — The same showcases and sales on the home page for a visitor who has not signed in, each counted down to: "Summer Game Fest starts in 2 days"
- **Release Calendar** — A year ahead for your games, a month at a time: releases on their day, what is known only to its month, quarter or year in a band for that period, the showcases and sales across their days, and what is announced with no date yet
- **Game Details** — View release dates, platforms, genres, and descriptions
- **User Profiles** — Track your own stats and history

---

## Tech Stack

### Frontend
| Technology | Purpose |
|---|---|
| [React 19](https://react.dev/) | UI framework |
| [TypeScript](https://www.typescriptlang.org/) | Type-safe JavaScript |
| [Vite](https://vitejs.dev/) | Build tool & dev server |
| [React Router 8](https://reactrouter.com/) (framework mode) | Routing & server-side rendering |

### Backend
| Technology | Purpose |
|---|---|
| [ASP.NET Core](https://dotnet.microsoft.com/en-us/apps/aspnet) (.NET 10) | REST API & server |
| C# | Server-side language |

---

## Getting Started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download)
- [Node.js 24+](https://nodejs.org/)

### Configure secrets

IGDB credentials are never committed. Set them once per machine:

```bash
cd MyVideoGameList.Server
dotnet user-secrets set "Igdb:ClientId" "<your client id>"
dotnet user-secrets set "Igdb:ClientSecret" "<your client secret>"
```

Get them from the [Twitch developer console](https://dev.twitch.tv/console/apps). Deployed
environments supply the same values as `Igdb__ClientId` / `Igdb__ClientSecret` environment
variables instead.

### Run locally

The client is server-rendered, so it runs its own Node server rather than being served by
ASP.NET. **Two processes, two terminals:**

```bash
# Terminal 1 - the API
cd MyVideoGameList.Server
dotnet run

# Terminal 2 - the SSR front end
cd myvideogamelist.client
npm install
npm run dev
```

Open the URL printed by `npm run dev` (https://localhost:58546 by default) — **not** the
backend's URL. The dev server renders pages and forwards `/api/*` to ASP.NET on
`http://localhost:5039`. Override that with `API_BASE_URL` if the backend runs elsewhere.

`dotnet run` alone will start the API only; it no longer serves the front end.

> **Use `npm run dev`, not `npm start`.**
> `npm start` serves the production build, which has no `/api` proxy — pages render but
> every client-side request 404s. In a real deployment something in front of both routes `/api/*`
> to the API and everything else to the SSR server (here the load balancer behind CloudFront;
> nginx would do elsewhere); `npm run dev` stands in for that locally. See
> [Serving the production build](#serving-the-production-build).

### Other commands

```bash
cd myvideogamelist.client
npm run lint         # ESLint
npm run typecheck    # generate route types, then tsc
npm run build        # production build
npm run e2e          # the browser smoke test: needs `docker compose up -d --wait`, and once,
                     # `npx playwright install chromium`
npm run lighthouse   # Lighthouse on five pages of the same build, phone and desktop: needs what
                     # `npm run e2e` does, and IGDB's image host to be reachable
npm run audit        # npm audit, failing at high and critical; `npm run audit:lighthouse` does the
                     # same over Lighthouse CI's own lock file

cd ..
dotnet test MyVideoGameList.Server.Tests/MyVideoGameList.Server.Tests.csproj                     # server unit tests
dotnet test MyVideoGameList.Server.IntegrationTests/MyVideoGameList.Server.IntegrationTests.csproj   # the API over PostgreSQL; needs Docker
dotnet format MyVideoGameList.slnx                                                               # the house style, as .editorconfig says
```

### Serving the production build

`npm start` runs the SSR server the image runs, `server/index.ts`, on port 3000. It will not start
without `BALANCER_IDLE_TIMEOUT_SECONDS`, which a deployment's task definition sets from the
balancer's own setting (ADR 0093); locally any whole number of seconds will do, such as `60`. It
renders pages correctly — server-side loaders call the API directly via `API_BASE_URL` — but it
does **not** proxy `/api`, so any request the browser makes will 404.

That is the correct production shape: the SSR server is not meant to be the API gateway. To
exercise the built app end to end locally you need something in front of both, for example
nginx routing `/api/*` to `http://localhost:5039` and `/*` to `http://localhost:3000`.

The browser smoke test, `npm run e2e`, does exactly that for one test: it serves the build and the
API side by side, with a stand-in in front of both that routes as the deployed load balancer does,
and one for IGDB behind the API. See
[ADR 0060](docs/decisions/0060-one-browser-test-over-the-production-shape.md).

Health endpoints: `/healthz` (liveness) and `/readyz` (database + IGDB reachability).

---

## Project docs

| File | What it is |
|---|---|
| [`CLAUDE.md`](CLAUDE.md) | Working instructions: commands, layout, gotchas |
| [`.claude/rules/`](.claude/rules/) | Backend and frontend conventions, scoped by path |
| [`docs/decisions/`](docs/decisions/) | Architecture decision records — why the code is like this |
| [`ROADMAP.md`](ROADMAP.md) | Forward-looking plan |

---

## CI

Every pull request, whatever branch it targets, and every push to `master` are validated by GitHub
Actions: the client is linted, type-checked and built; the server is built, unit-tested and checked
against the house style in `.editorconfig`, and its integration suite runs against PostgreSQL in a
container; a browser smoke test runs the production build and the API behind a stand-in for what
routes between them, and Lighthouse audits five of its pages; every package on both sides is
audited for known vulnerabilities, daily as well; every commit is scanned for secrets; both images are built, and
the SSR one started; and CodeQL analyses both languages and the workflows. See
[ADR 0061](docs/decisions/0061-ci-gates-every-pull-request.md).

[![CI](../../actions/workflows/ci.yml/badge.svg)](../../actions/workflows/ci.yml)
