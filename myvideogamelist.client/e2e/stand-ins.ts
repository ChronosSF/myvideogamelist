import { createHash, randomUUID } from 'node:crypto';
import {
    createServer,
    request,
    type IncomingHttpHeaders,
    type IncomingMessage,
    type OutgoingHttpHeaders,
    type Server,
    type ServerResponse,
} from 'node:http';
import type { BrowserContext } from '@playwright/test';

/**
 * What surrounds the stack under test: the two things a runner cannot have, stood in for. In front of
 * the two processes, what routes between them when deployed, the distribution and the balancer behind
 * it; behind the API, IGDB, Cloudflare's siteverify for the sign-up's check (ADR 0092), and Google's three
 * addresses for signing in with it (ADR 0113), on the same port. Both run in the test runner's own process as its global setup, which
 * Playwright starts once the two servers are answering and stops before it stops them. The API and the
 * SSR server are processes of their own, as they are deployed (ADR 0060). The Lighthouse audit runs
 * the same two on ports of its own, with an IGDB that knows real games (`lighthouse/harness.ts`, ADR
 * 0068).
 */

/** Where one run's four servers listen: the two under test, and the two stand-ins. */
export interface HarnessPorts {
    api: number;
    igdb: number;
    ssr: number;
    distribution: number;
}

/**
 * Fixed rather than picked by the system, because the API is told where IGDB is as it starts, before
 * these stand-ins exist. Nothing already running is reused: Playwright refuses to start the run when
 * something answers on the API's or the SSR server's port, and the stand-ins' ports are taken by
 * listening on them, so one already in use fails the run when it reaches the global setup.
 *
 * Clear of `dotnet run` and `npm run dev` (5039, 58546) and of the ports a worktree previews on (5139,
 * 58646). And below 32768, out of the range Windows and Linux hand out for outgoing connections, where
 * Windows also reserves blocks of ports at boot for Hyper-V.
 */
export const PORTS = { api: 5180, igdb: 5181, ssr: 5182, distribution: 5183 } as const satisfies HarnessPorts;

/**
 * Loopback by address rather than by name, so that nothing depends on which of IPv4 and IPv6 a name
 * resolves to first. The browser is the exception: it opens `localhost`, as an address bar would.
 */
export const loopback = (port: number) => `http://127.0.0.1:${port}`;

export const SITE = `http://localhost:${PORTS.distribution}`;

/** What the API is given to sign in to IGDB with. The stand-in accepts these and nothing else. */
export const IGDB_CLIENT = { id: 'smoke-test', secret: 'smoke-test-secret' } as const;

const TOKEN = 'smoke-test-token';

/**
 * Cloudflare's published Turnstile test keys that always pass, and the token their widget hands over
 * (ADR 0092). The API is given the keys; the stand-in for siteverify passes this token with this secret
 * and refuses anything else, as Cloudflare's test secret would not, so a page that sent no token, or an
 * API that asked with the wrong secret, fails the run.
 */
export const TURNSTILE = {
    siteKey: '1x00000000000000000000AA',
    secret: '1x0000000000000000000000000000000AA',
    token: 'XXXX.DUMMY.TOKEN.XXXX',
} as const;

/**
 * Turnstile's script as a run's browser is served it, in place of Cloudflare's, which the run never
 * reaches: a widget that, drawn with the site key the API hands the page, says so in the form and hands
 * over the test token at once. Any other site key is an error, as Cloudflare's would be.
 */
const TURNSTILE_SCRIPT = `window.turnstile = {
    render(container, options) {
        const passed = options.sitekey === ${JSON.stringify(TURNSTILE.siteKey)};
        container.textContent = passed ? 'Turnstile stand-in: passed' : 'Turnstile stand-in: wrong site key';
        setTimeout(() => passed ? options.callback(${JSON.stringify(TURNSTILE.token)}) : options['error-callback']('400020'));
        return 'stand-in';
    },
    remove() {},
};`;

/**
 * Serves `TURNSTILE_SCRIPT` at the address the sign-up form loads Turnstile's script from. Call it after
 * any route that refuses third parties: Playwright tries the most recently added route first.
 */
export async function standInForTurnstile(context: BrowserContext): Promise<void> {
    await context.route('https://challenges.cloudflare.com/turnstile/v0/api.js*', route =>
        route.fulfill({ contentType: 'text/javascript', body: TURNSTILE_SCRIPT }));
}

/**
 * The games this IGDB knows: every id from two billion up, each with the same title. That is far past
 * any real IGDB id, and still an `int` to the API. A run asks for an id no earlier run has, so the
 * API's own copy of a game an earlier run looked at (ADR 0035) can never answer for this one.
 */
export const GAMES = { firstId: 2_000_000_000, title: 'Smoke Test Quest' } as const;

/**
 * A game as IGDB sends one: snake_case, with only the fields this test reads, whatever fields a query
 * asks for. No cover, artwork or video, so the browser is never sent to IGDB's image host or to
 * YouTube.
 */
const gameRow = (id: number) => ({
    id,
    name: GAMES.title,
    summary: 'A game that exists only in the browser smoke test, answered by its stand-in for IGDB.',
});

/**
 * Hop-by-hop headers, which describe one connection rather than the request, so a proxy does not pass
 * them on. Everything else is passed on, `Host` and cookies included, as the distribution forwards
 * every viewer header on its way to the API.
 */
const HOP_BY_HOP = new Set(['connection', 'keep-alive', 'proxy-connection', 'te', 'trailer', 'transfer-encoding', 'upgrade']);

function endToEnd(headers: IncomingHttpHeaders): OutgoingHttpHeaders {
    return Object.fromEntries(Object.entries(headers).filter(([name]) => !HOP_BY_HOP.has(name)));
}

/** The same for a response's raw headers, which keep every `Set-Cookie` as a header of its own. */
function endToEndRaw(raw: string[]): string[] {
    const kept: string[] = [];
    for (let i = 0; i < raw.length; i += 2) {
        if (!HOP_BY_HOP.has(raw[i].toLowerCase())) kept.push(raw[i], raw[i + 1]);
    }
    return kept;
}

/**
 * Where a request goes when deployed. The balancer routes (`infra/src/Infra/AppStack.cs`): `/api/*` to
 * the API and everything else to the SSR server, as its first and last rules do. The rule between them,
 * `/healthz` and `/readyz` to the API, is left out, since no page asks for either. In front of it the
 * distribution (`Edge.cs`) has one origin and decides what is cached and forwarded, and outside `/api/*`
 * it allows only GET and HEAD, so anything else there is refused here too. Nothing else of the two —
 * no cache, no basic auth, no TLS. The routing is what ADR 0003's failure is about: without it the pages
 * still render, since their loaders reach the API directly, and every request the browser makes to the
 * API fails on the SSR server, a read with a 404 and a write with a 405.
 */
function forwardAsTheEdge(viewer: IncomingMessage, reply: ServerResponse, origins: { api: string; ssr: string }) {
    const path = viewer.url ?? '/';
    const toApi = path.startsWith('/api/');

    if (!toApi && viewer.method !== 'GET' && viewer.method !== 'HEAD') {
        reply.writeHead(403).end();
        return;
    }

    const origin = new URL(toApi ? origins.api : origins.ssr);
    const forwarded = request(
        { host: origin.hostname, port: origin.port, method: viewer.method, path, headers: endToEnd(viewer.headers) },
        answer => {
            reply.writeHead(answer.statusCode ?? 502, answer.statusMessage, endToEndRaw(answer.rawHeaders));
            // Either side going away mid-answer ends the other. The browser drops a page's requests
            // when it reloads, and the servers are stopped at the end of a run; unhandled, the error
            // an interrupted answer raises would fail a run whose test had passed.
            answer.on('error', () => reply.destroy());
            reply.on('close', () => answer.destroy());
            answer.pipe(reply);
        },
    );

    forwarded.on('error', () => {
        // Cut off mid-answer: destroyed rather than ended, so the browser cannot take half a body
        // for all of it. Not reached at all: a 502, as CloudFront answers an origin it cannot reach.
        if (reply.headersSent) reply.destroy();
        else reply.writeHead(502).end();
    });
    viewer.on('error', () => forwarded.destroy());
    viewer.pipe(forwarded);
}

async function readBody(message: IncomingMessage): Promise<string> {
    const chunks: Buffer[] = [];
    for await (const chunk of message) chunks.push(chunk as Buffer);
    return Buffer.concat(chunks).toString('utf8');
}

function json(reply: ServerResponse, status: number, body: unknown) {
    reply.writeHead(status, { 'Content-Type': 'application/json' }).end(JSON.stringify(body));
}

/**
 * The ids a query looks games up by: the game page's lookup and the game cache's, `where id = 12;` and
 * `where id = (12,34);`. None for any other query.
 */
export function idsIn(query: string): number[] {
    return /where id = \(?([\d,]+)\)?;/.exec(query)?.[1].split(',').map(Number) ?? [];
}

/** The games a query looks up by id, among the ones the smoke test's IGDB knows. */
function gamesLookedUp(query: string): object[] {
    return idsIn(query).filter(id => id >= GAMES.firstId).map(gameRow);
}

/** Where the API is told siteverify is, on the IGDB stand-in's port. */
export const TURNSTILE_SITEVERIFY = '/turnstile/v0/siteverify';

/**
 * Google, as far as a run signs in with it (ADR 0113): a client the API is given, and Google's three addresses
 * on the IGDB stand-in's port, which the API accepts in Development and on a loopback address only. The page
 * a person consents on is the authorization address, which sends the browser straight back with a code for
 * whoever a test named last, at `GOOGLE.next`.
 */
export const GOOGLE = {
    clientId: 'smoke-test-google',
    clientSecret: 'smoke-test-google-secret',
    authorization: '/google/authorize',
    token: '/google/token',
    userInformation: '/google/userinfo',
    /** Where a test names the next person to sign in: `{ sub, email }`, posted by the test itself. */
    next: '/google/next',
} as const;

/** A person with a Google account, as its userinfo describes them. */
interface GooglePerson {
    sub: string;
    email: string;
}

/** The stand-in's state: who signs in next, and each code and token it issued, with what they were issued for. */
const google = {
    next: null as GooglePerson | null,
    codes: new Map<string, { person: GooglePerson; redirectUri: string; challenge: string }>(),
    tokens: new Map<string, GooglePerson>(),
};

/**
 * Google's three addresses, checked as Google checks them: the client, a redirect address the same at both
 * ends, and the code verifier against the challenge (PKCE, S256), so that an API that sent the wrong address
 * or no verifier fails the run.
 */
function answerAsGoogle(asked: IncomingMessage, reply: ServerResponse, path: string, body: string): boolean {
    const url = new URL(path, 'http://stand-in');
    const refuse = (status: number, error: string) => {
        console.warn(`[Google stand-in] ${asked.method} ${url.pathname}: ${status} ${error}`);
        json(reply, status, { error });
        return true;
    };

    if (asked.method === 'POST' && url.pathname === GOOGLE.next) {
        google.next = JSON.parse(body) as GooglePerson;
        reply.writeHead(204).end();
        return true;
    }

    if (asked.method === 'GET' && url.pathname === GOOGLE.authorization) {
        const query = url.searchParams;
        const redirectUri = query.get('redirect_uri');
        if (query.get('client_id') !== GOOGLE.clientId || redirectUri === null || google.next === null
            || query.get('code_challenge_method') !== 'S256' || query.get('code_challenge') === null) {
            return refuse(400, 'invalid_request');
        }

        const code = randomUUID();
        google.codes.set(code, { person: google.next, redirectUri, challenge: query.get('code_challenge')! });
        const back = new URL(redirectUri);
        back.searchParams.set('code', code);
        back.searchParams.set('state', query.get('state') ?? '');
        reply.writeHead(302, { Location: back.toString() }).end();
        return true;
    }

    if (asked.method === 'POST' && url.pathname === GOOGLE.token) {
        const form = new URLSearchParams(body);
        const issued = google.codes.get(form.get('code') ?? '');
        const verifier = form.get('code_verifier') ?? '';
        if (issued === undefined
            || form.get('client_id') !== GOOGLE.clientId
            || form.get('client_secret') !== GOOGLE.clientSecret
            || form.get('redirect_uri') !== issued.redirectUri
            || createHash('sha256').update(verifier).digest('base64url') !== issued.challenge) {
            return refuse(400, 'invalid_grant');
        }

        google.codes.delete(form.get('code')!);
        const token = randomUUID();
        google.tokens.set(token, issued.person);
        json(reply, 200, { access_token: token, token_type: 'Bearer', expires_in: 3599, scope: 'openid email' });
        return true;
    }

    if (asked.method === 'GET' && url.pathname === GOOGLE.userInformation) {
        const person = google.tokens.get(asked.headers.authorization?.replace(/^Bearer /, '') ?? '');
        if (person === undefined) return refuse(401, 'invalid_token');
        json(reply, 200, { sub: person.sub, email: person.email, email_verified: true });
        return true;
    }

    return false;
}

/** What a stand-in for IGDB answers a query with, given the endpoint it was sent to. */
export type IgdbAnswer = (endpoint: string, query: string) => unknown[];

/**
 * IGDB, as far as a run reaches it, at the two addresses the API is configured with: Twitch's token
 * endpoint, and the query endpoints under `/v4`. A query needs the token the stand-in issued, and is
 * answered with whatever `answer` makes of it.
 */
async function answerAsIgdb(asked: IncomingMessage, reply: ServerResponse, answer: IgdbAnswer) {
    const body = await readBody(asked);
    const path = asked.url ?? '/';

    const refuse = (status: number, message: string) => {
        console.warn(`[IGDB stand-in] ${asked.method} ${path}: ${status} ${message}`);
        json(reply, status, { message });
    };

    if (path.startsWith('/google/') && answerAsGoogle(asked, reply, path, body)) return;

    // Cloudflare's siteverify, in the shapes it answered live for its test secrets (ADR 0092).
    if (asked.method === 'POST' && path === TURNSTILE_SITEVERIFY) {
        const form = new URLSearchParams(body);
        const passed = form.get('secret') === TURNSTILE.secret && form.get('response') === TURNSTILE.token;
        if (!passed) console.warn(`[Turnstile stand-in] refused a token: ${form.get('response') ?? 'none'}`);
        return json(reply, 200, passed
            ? { success: true, 'error-codes': [], hostname: 'example.com' }
            : { success: false, 'error-codes': ['invalid-input-response'], messages: [] });
    }

    if (asked.method === 'POST' && path === '/oauth2/token') {
        const form = new URLSearchParams(body);
        if (form.get('grant_type') !== 'client_credentials'
            || form.get('client_id') !== IGDB_CLIENT.id
            || form.get('client_secret') !== IGDB_CLIENT.secret) {
            return refuse(400, 'invalid client');
        }
        return json(reply, 200, { access_token: TOKEN, expires_in: 3600, token_type: 'bearer' });
    }

    const endpoint = asked.method === 'POST' ? /^\/v4\/(\w+)$/.exec(path)?.[1] : undefined;
    if (endpoint === undefined) return refuse(404, 'not an IGDB endpoint');

    if (asked.headers.authorization !== `Bearer ${TOKEN}` || asked.headers['client-id'] !== IGDB_CLIENT.id) {
        return refuse(401, 'not the token this stand-in issued');
    }

    json(reply, 200, answer(endpoint, body));
}

function listen(server: Server, port: number): Promise<Server> {
    return new Promise((resolve, reject) => {
        server.once('error', reject);
        server.listen(port, '127.0.0.1', () => {
            server.off('error', reject);
            resolve(server);
        });
    });
}

function close(server: Server): Promise<void> {
    server.closeAllConnections();
    return new Promise(resolve => server.close(() => resolve()));
}

/** Both stand-ins, on the given ports, with IGDB answering through `answer`. What it returns stops them. */
export async function startStandIns(ports: HarnessPorts, answer: IgdbAnswer): Promise<() => Promise<void>> {
    const igdb = await listen(
        createServer((asked, reply) => void answerAsIgdb(asked, reply, answer).catch(() => reply.destroy())),
        ports.igdb,
    );

    try {
        const origins = { api: loopback(ports.api), ssr: loopback(ports.ssr) };
        const edge = await listen(
            createServer((viewer, reply) => forwardAsTheEdge(viewer, reply, origins)),
            ports.distribution,
        );
        return async () => {
            await Promise.all([close(edge), close(igdb)]);
        };
    } catch (error) {
        await close(igdb);
        throw error;
    }
}

/**
 * The smoke test's global setup. What it returns is the run's teardown. Its IGDB answers a lookup of
 * its games with those games, and everything else — a Steam id, completion times, a release date —
 * with nothing, which is what IGDB says of a game it knows little about. So no Steam id is found, and
 * the API never asks Steam for news.
 */
export default function startSmokeStandIns(): Promise<() => Promise<void>> {
    return startStandIns(PORTS, (endpoint, query) => (endpoint === 'games' ? gamesLookedUp(query) : []));
}
