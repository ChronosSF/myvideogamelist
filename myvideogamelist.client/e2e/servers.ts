import { fileURLToPath } from 'node:url';
import type { PlaywrightTestConfig } from '@playwright/test';
import { outboxFor } from './outbox';
import { GOOGLE, IGDB_CLIENT, loopback, TURNSTILE, TURNSTILE_SITEVERIFY, type HarnessPorts } from './stand-ins';

/** Resolved from this file, so that a config anywhere can start the servers. */
const API_PROJECT = fileURLToPath(new URL('../../MyVideoGameList.Server', import.meta.url));
const CLIENT = fileURLToPath(new URL('..', import.meta.url));

/**
 * What Development would log at Information and a failed run's log is better without: every SQL
 * statement, and each IGDB call five times over. Arguments rather than environment variables, because a
 * name with dots in it does not survive the shell the API is started through on Linux.
 */
const QUIETER = ['Microsoft.EntityFrameworkCore.Database.Command', 'System.Net.Http.HttpClient', 'Polly']
    .map(category => `--Logging:LogLevel:${category}=Warning`)
    .join(' ');

/**
 * The two servers under test, started as they are deployed (ADR 0060 §1): the API under `dotnet run`,
 * and the front end's production build under `server/index.ts`, the server the image runs (ADR 0093),
 * two processes that know nothing of each other. Playwright starts both, waits until each answers, and stops both afterwards. The smoke
 * test and the Lighthouse audit (ADR 0068) start them the same way, each on its own ports and database.
 *
 * `site` is the origin the browser opens, given to the front end as `SITE_URL` with `SITE_INDEXABLE`
 * set, as a production deployment sets both (ADR 0036). Without it the front end says `noindex` on
 * every response, which the smoke test does not mind and an audit of what a crawler is told would.
 */
export function serversUnderTest(
    ports: HarnessPorts,
    { database, site }: { database: string; site?: string },
): NonNullable<PlaywrightTestConfig['webServer']> {
    const api = loopback(ports.api);
    const igdb = loopback(ports.igdb);

    return [
        {
            name: 'API',
            // In CI the job has built the API in the step before. Anywhere else this builds it first, so
            // a run never tests an API older than its sources.
            command: `dotnet run --no-launch-profile${process.env.CI ? ' --no-build' : ''} -- ${QUIETER}`,
            cwd: API_PROJECT,
            // Liveness, which asks nothing of IGDB. It answers once the migrations have run.
            url: `${api}/healthz`,
            // A build, when the API's sources have changed since the last one, and the migrations.
            timeout: 180_000,
            reuseExistingServer: false,
            stdout: 'pipe',
            env: {
                // Development, unlike anything deployed (ADR 0044), for the one thing it does that a
                // deployment's migration task does instead: the API migrates its own database as it
                // starts. ADR 0060 says what else Development changes, and why it is still this.
                ASPNETCORE_ENVIRONMENT: 'Development',
                ASPNETCORE_URLS: api,
                ConnectionStrings__DefaultConnection: database,
                // The stand-in, and credentials only it accepts. Development loads a developer's user
                // secrets, IGDB's real credentials among them, and these take precedence over them, so
                // those are never used and never sent anywhere.
                Igdb__BaseUrl: `${igdb}/v4`,
                Igdb__TokenUrl: `${igdb}/oauth2/token`,
                Igdb__ClientId: IGDB_CLIENT.id,
                Igdb__ClientSecret: IGDB_CLIENT.secret,
                // Every email into a folder of this harness's own, which the tests read a confirmation
                // link from, with links to the origin the browser opens (ADR 0088, 0089).
                Email__OutboxPath: outboxFor(ports),
                Email__SiteUrl: site ?? `http://localhost:${ports.distribution}`,
                // Cloudflare's test keys, over any a developer's user secrets hold, and its siteverify
                // stood in for beside IGDB's, so the sign-up's check reaches no third party (ADR 0092).
                Turnstile__SiteKey: TURNSTILE.siteKey,
                Turnstile__SecretKey: TURNSTILE.secret,
                Turnstile__SiteVerifyUrl: `${igdb}${TURNSTILE_SITEVERIFY}`,
                // Google offered, with a client only the stand-in knows, at the stand-in's three addresses,
                // over any keys a developer's user secrets hold (ADR 0113).
                Authentication__Google__ClientId: GOOGLE.clientId,
                Authentication__Google__ClientSecret: GOOGLE.clientSecret,
                Authentication__Google__AuthorizationEndpoint: `${igdb}${GOOGLE.authorization}`,
                Authentication__Google__TokenEndpoint: `${igdb}${GOOGLE.token}`,
                Authentication__Google__UserInformationEndpoint: `${igdb}${GOOGLE.userInformation}`,
            },
        },
        {
            name: 'SSR',
            command: 'node server/index.ts',
            cwd: CLIENT,
            // A static file, so that being ready asks nothing of the API.
            url: `${loopback(ports.ssr)}/favicon.svg`,
            reuseExistingServer: false,
            stdout: 'pipe',
            env: {
                NODE_ENV: 'production',
                HOST: '127.0.0.1',
                PORT: String(ports.ssr),
                // Where the loaders reach the API: directly, as they do deployed, not through the
                // stand-in in front.
                API_BASE_URL: api,
                // Required, and here only so that the server starts: no balancer stands in front of it in
                // this harness, so the value need not be the App stack's, only a valid one (ADR 0093).
                BALANCER_IDLE_TIMEOUT_SECONDS: '60',
                ...(site === undefined ? {} : { SITE_URL: site, SITE_INDEXABLE: 'true' }),
            },
        },
    ];
}
